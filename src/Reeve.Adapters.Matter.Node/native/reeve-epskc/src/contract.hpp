#pragma once
#include <array>
#include <chrono>
#include <cstdint>
#include <functional>
#include <ostream>
#include <string>
#include <string_view>
#include <vector>

namespace reeve_epskc {
struct Arguments { std::string address; uint16_t port = 0; };
struct SecretCode {
  std::array<char, 16> bytes{};
  size_t size = 0;
  ~SecretCode();
  std::string_view view() const { return {bytes.data(), size}; }
  void clear();
};
enum class Status { success, security, io, timeout, coap, rejected, other };
enum class Outcome { success, usage, bad_code, unreachable, petition_rejected, consumed, internal, timeout };
struct ReadResult { Status status = Status::other; std::vector<uint8_t> bytes; };

class Session {
public:
  using Milliseconds = std::chrono::milliseconds;
  virtual ~Session() = default;
  virtual Status connect(const Arguments &, Milliseconds budget) = 0;
  virtual bool connected() const = 0;
  virtual ReadResult get_active(Milliseconds budget) = 0;
  virtual Status petition(Milliseconds budget) = 0;
  virtual void resign(Milliseconds budget) = 0;
  virtual void disconnect() = 0;
};

struct RunOptions {
  bool force_petition = false;
  std::chrono::milliseconds total_budget{30000};
  std::function<std::chrono::steady_clock::time_point()> now = [] { return std::chrono::steady_clock::now(); };
};

bool parse_arguments(const std::vector<std::string> &argv, Arguments &out);
bool read_code(int fd, SecretCode &code);
bool valid_code(std::string_view code);
bool write_hex(std::ostream &output, const std::vector<uint8_t> &dataset);
Outcome run(Session &session, const Arguments &args, std::ostream &output, const RunOptions &options = {});
int exit_code(Outcome outcome);
}
