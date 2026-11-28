#include "contract.hpp"
#include <arpa/inet.h>
#include <algorithm>
#include <charconv>
#include <cerrno>
#include <cstring>
#include <netdb.h>
#include <strings.h>
#include <unistd.h>

namespace reeve_epskc {
namespace {
using Clock = std::chrono::steady_clock;
struct DatasetWiper {
  std::vector<uint8_t> &bytes;
  ~DatasetWiper() { if (!bytes.empty()) ::explicit_bzero(bytes.data(), bytes.size()); }
};
constexpr auto kConnectBudget = std::chrono::seconds(30);
constexpr auto kConnectOnlyReadBudget = std::chrono::seconds(8);
constexpr auto kPetitionBudget = std::chrono::seconds(5);
constexpr auto kMinimumPetitionBudget = std::chrono::seconds(2);
constexpr auto kPetitionReadBudget = std::chrono::seconds(6);
constexpr auto kResignBudget = std::chrono::seconds(1);
constexpr auto kResignReserve = kResignBudget;
Clock::duration remaining(Clock::time_point deadline, const RunOptions &options) {
  return deadline - options.now();
}
Session::Milliseconds bounded(Clock::duration left, Clock::duration requested) {
  if (left <= Clock::duration::zero()) return Session::Milliseconds::zero();
  const auto amount = std::min(left, requested);
  return std::chrono::duration_cast<Session::Milliseconds>(amount);
}
Outcome pre_handshake(Status status) {
  switch (status) {
    case Status::security: return Outcome::bad_code;
    case Status::io: return Outcome::unreachable;
    case Status::timeout: return Outcome::timeout;
    default: return Outcome::internal;
  }
}
Outcome post_handshake(Status status, bool petition) {
  if (status == Status::timeout) return Outcome::timeout;
  if (petition && status == Status::rejected) return Outcome::petition_rejected;
  return Outcome::consumed;
}
}

SecretCode::~SecretCode() { clear(); }
void SecretCode::clear() {
  ::explicit_bzero(bytes.data(), bytes.size());
  size = 0;
}

bool parse_arguments(const std::vector<std::string> &argv, Arguments &out) {
  if (argv.size() != 3 || argv[1].empty()) return false;
  addrinfo hints{};
  hints.ai_flags = AI_NUMERICHOST;
  hints.ai_family = AF_UNSPEC;
  addrinfo *resolved = nullptr;
  const int address_result = getaddrinfo(argv[1].c_str(), nullptr, &hints, &resolved);
  if (address_result != 0) return false;
  freeaddrinfo(resolved);
  unsigned port = 0;
  const auto *begin = argv[2].data();
  const auto *end = begin + argv[2].size();
  const auto result = std::from_chars(begin, end, port);
  if (result.ec != std::errc{} || result.ptr != end || port == 0 || port > 65535) return false;
  out = {argv[1], static_cast<uint16_t>(port)};
  return true;
}

bool valid_code(std::string_view code) { return code.size() >= 6 && code.size() <= 16; }

bool read_code(int fd, SecretCode &code) {
  code.clear();
  for (;;) {
    char byte = 0;
    const auto count = ::read(fd, &byte, 1);
    if (count == 0) { ::explicit_bzero(&byte, sizeof(byte)); return false; }
    if (count < 0) {
      const int saved_errno = errno;
      ::explicit_bzero(&byte, sizeof(byte));
      if (saved_errno == EINTR) continue;
      return false;
    }
    if (byte == '\n') {
      ::explicit_bzero(&byte, sizeof(byte));
      return valid_code(code.view());
    }
    if (byte == '\r' || code.size == code.bytes.size()) {
      ::explicit_bzero(&byte, sizeof(byte));
      code.clear();
      return false;
    }
    code.bytes[code.size++] = byte;
    ::explicit_bzero(&byte, sizeof(byte));
  }
}

bool write_hex(std::ostream &output, const std::vector<uint8_t> &dataset) {
  static constexpr char digits[] = "0123456789abcdef";
  if (dataset.empty()) return false;
  for (const auto byte : dataset) output.put(digits[byte >> 4]).put(digits[byte & 0x0f]);
  output.put('\n');
  return static_cast<bool>(output);
}

Outcome run(Session &session, const Arguments &args, std::ostream &output, const RunOptions &options) {
  const auto deadline = options.now() + options.total_budget;
  bool petition_attempted = false;
  bool handshake_completed = false;
  Outcome result = Outcome::internal;
  std::vector<uint8_t> dataset;
  DatasetWiper wipe_dataset{dataset};
  const auto left = [&] { return remaining(deadline, options); };
  try {
    auto budget = bounded(left(), kConnectBudget);
    if (budget.count() == 0) result = Outcome::timeout;
    else {
      const auto connected = session.connect(args, budget);
      if (connected != Status::success) result = pre_handshake(connected);
      else {
        handshake_completed = true;
        const auto read_budget = bounded(left() - kResignReserve, kConnectOnlyReadBudget);
        if (read_budget.count() == 0) result = Outcome::timeout;
        else {
          ReadResult read;
          if (options.force_petition) read.status = Status::coap;
          else read = session.get_active(read_budget);
          bool have_dataset = read.status == Status::success && !read.bytes.empty();
          const bool fallback = options.force_petition ||
              read.status == Status::coap || read.status == Status::timeout;
          if (!have_dataset && fallback &&
              left() >= kMinimumPetitionBudget + kPetitionReadBudget + kResignReserve && session.connected()) {
            const auto petition_budget = bounded(left() - kPetitionReadBudget - kResignReserve, kPetitionBudget);
            if (petition_budget < kMinimumPetitionBudget) result = Outcome::timeout;
            else {
              petition_attempted = true;
              const auto petition_status = session.petition(petition_budget);
              if (petition_status != Status::success) result = post_handshake(petition_status, true);
              else {
                const auto final_read_budget = bounded(left() - kResignReserve, kPetitionReadBudget);
                if (final_read_budget.count() == 0) result = Outcome::timeout;
                else {
                  read = session.get_active(final_read_budget);
                  have_dataset = read.status == Status::success && !read.bytes.empty();
                  result = have_dataset ? Outcome::success : post_handshake(read.status, true);
                }
              }
            }
          } else {
            result = have_dataset ? Outcome::success : post_handshake(read.status, false);
          }
          if (have_dataset) dataset = std::move(read.bytes);
        }
      }
    }
  } catch (...) {
    result = handshake_completed ? Outcome::consumed : Outcome::internal;
  }

  if (petition_attempted) {
    try {
      const auto resign_budget = bounded(left(), kResignBudget);
      session.resign(resign_budget);
    } catch (...) {}
  }
  try { session.disconnect(); } catch (...) { if (result != Outcome::success) result = Outcome::internal; }
  if (result == Outcome::success && !write_hex(output, dataset)) result = Outcome::internal;
  return result;
}

int exit_code(Outcome outcome) {
  switch (outcome) {
    case Outcome::success: return 0;
    case Outcome::usage: return 2;
    case Outcome::bad_code: return 3;
    case Outcome::unreachable: return 4;
    case Outcome::petition_rejected: return 5;
    case Outcome::consumed: return 6;
    case Outcome::internal: return 7;
    case Outcome::timeout: return 8;
  }
  return 7;
}
}
