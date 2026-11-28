#include "contract.hpp"
#include <algorithm>
#include <cstdio>
#include <sstream>
#include <unistd.h>

namespace {
int failures = 0;
#define CHECK(value) do { if (!(value)) { std::fprintf(stderr, "%s:%d: check failed: %s\n", __FILE__, __LINE__, #value); ++failures; } } while (false)

struct FakeClock {
  std::chrono::steady_clock::time_point current{};
  std::chrono::steady_clock::time_point now() const { return current; }
  void advance(std::chrono::milliseconds amount) { current += amount; }
};

struct FakeSession final : reeve_epskc::Session {
  reeve_epskc::Status connect_status = reeve_epskc::Status::success;
  reeve_epskc::Status petition_status = reeve_epskc::Status::success;
  std::vector<reeve_epskc::ReadResult> reads;
  std::vector<std::string> calls;
  std::vector<Milliseconds> budgets;
  size_t next_read = 0;
  bool is_connected = false;
  FakeClock *clock = nullptr;
  std::chrono::milliseconds advance_connect{0};
  std::chrono::milliseconds advance_first_read{0};
  bool disconnect_on_failed_read = false;
  bool advance_timeout_read_by_budget = false;
  std::chrono::milliseconds petition_elapsed{0};
  int throw_on_read_at = -1;
  mutable int connected_checks = 0;

  reeve_epskc::Status connect(const reeve_epskc::Arguments &, Milliseconds budget) override {
    calls.emplace_back("connect"); budgets.push_back(budget);
    if (clock) clock->advance(advance_connect);
    is_connected = connect_status == reeve_epskc::Status::success;
    return connect_status;
  }
  bool connected() const override { ++connected_checks; return is_connected; }
  reeve_epskc::ReadResult get_active(Milliseconds budget) override {
    calls.emplace_back("get"); budgets.push_back(budget);
    if (static_cast<int>(next_read) == throw_on_read_at) throw 1;
    if (clock && next_read == 0) clock->advance(advance_first_read);
    if (next_read >= reads.size()) return {};
    auto result = reads[next_read++];
    if (clock && advance_timeout_read_by_budget && result.status == reeve_epskc::Status::timeout)
      clock->advance(budget);
    if (disconnect_on_failed_read && result.status != reeve_epskc::Status::success) is_connected = false;
    return result;
  }
  reeve_epskc::Status petition(Milliseconds budget) override {
    calls.emplace_back("petition"); budgets.push_back(budget);
    if (clock) clock->advance(petition_elapsed);
    return petition_status;
  }
  void resign(Milliseconds budget) override { calls.emplace_back("resign"); budgets.push_back(budget); }
  void disconnect() override { calls.emplace_back("disconnect"); is_connected = false; }
};

using namespace reeve_epskc;
const Arguments endpoint{"127.0.0.1", 5684};

Outcome run_case(FakeSession &fake, std::ostringstream &out, RunOptions options = {}) {
  return run(fake, endpoint, out, options);
}
void test_arguments_and_code() {
  Arguments result{};
  CHECK(parse_arguments({"helper", "127.0.0.1", "5684"}, result));
  CHECK(parse_arguments({"helper", "2001:db8::1", "5684"}, result));
  CHECK(parse_arguments({"helper", "fe80::1%lo", "5684"}, result));
  CHECK(!parse_arguments({"helper", "localhost", "5684"}, result));
  CHECK(!parse_arguments({"helper", "127.0.0.1", "65536"}, result));
  CHECK(!parse_arguments({"helper", "127.0.0.1", "5684", "secret"}, result));
  CHECK(valid_code("123456"));
  CHECK(valid_code("1234567890123456"));
  CHECK(!valid_code("12345"));
  CHECK(!valid_code("12345678901234567"));

  int pipes[2];
  CHECK(pipe(pipes) == 0);
  CHECK(write(pipes[1], "123456789\n", 10) == 10);
  close(pipes[1]);
  SecretCode secret;
  CHECK(read_code(pipes[0], secret));
  CHECK(secret.view() == "123456789");
  close(pipes[0]);
  secret.clear();
  CHECK(secret.size == 0);
  for (char byte : secret.bytes) CHECK(byte == 0);

  CHECK(pipe(pipes) == 0);
  CHECK(write(pipes[1], "12345\n", 6) == 6);
  close(pipes[1]);
  CHECK(!read_code(pipes[0], secret));
  close(pipes[0]);
}

void test_connect_only_success_and_pre_handshake_mapping() {
  FakeSession direct;
  direct.reads.push_back({Status::success, {0x01, 0xab, 0x00}});
  std::ostringstream output;
  CHECK(exit_code(run_case(direct, output)) == 0);
  CHECK(output.str() == "01ab00\n");
  CHECK((direct.calls == std::vector<std::string>{"connect", "get", "disconnect"}));

  FakeSession rejected;
  rejected.connect_status = Status::security;
  output.str(""); output.clear();
  CHECK(exit_code(run_case(rejected, output)) == 3);
  CHECK(output.str().empty());
  CHECK((rejected.calls == std::vector<std::string>{"connect", "disconnect"}));

  FakeSession unreachable;
  unreachable.connect_status = Status::io;
  CHECK(exit_code(run_case(unreachable, output)) == 4);
}

void test_petition_fallback_and_resign_paths() {
  FakeSession fallback;
  fallback.reads = {{Status::coap, {}}, {Status::success, {0xaa}}};
  std::ostringstream output;
  CHECK(exit_code(run_case(fallback, output)) == 0);
  CHECK((fallback.calls == std::vector<std::string>{"connect", "get", "petition", "get", "resign", "disconnect"}));
  CHECK(output.str() == "aa\n");

  FakeSession read_failure;
  read_failure.reads = {{Status::timeout, {}}, {Status::io, {}}};
  output.str(""); output.clear();
  CHECK(exit_code(run_case(read_failure, output)) == 6);
  CHECK(output.str().empty());
  CHECK((read_failure.calls == std::vector<std::string>{"connect", "get", "petition", "get", "resign", "disconnect"}));

  FakeSession petition_rejected;
  petition_rejected.reads = {{Status::coap, {}}};
  petition_rejected.petition_status = Status::rejected;
  CHECK(exit_code(run_case(petition_rejected, output)) == 5);
  CHECK((petition_rejected.calls == std::vector<std::string>{"connect", "get", "petition", "resign", "disconnect"}));

  FakeSession petition_timeout;
  petition_timeout.reads = {{Status::coap, {}}};
  petition_timeout.petition_status = Status::timeout;
  CHECK(exit_code(run_case(petition_timeout, output)) == 8);
  CHECK((petition_timeout.calls == std::vector<std::string>{"connect", "get", "petition", "resign", "disconnect"}));

  FakeSession forced;
  forced.reads = {{Status::success, {0x11}}};
  RunOptions force_options; force_options.force_petition = true;
  output.str(""); output.clear();
  CHECK(exit_code(run_case(forced, output, force_options)) == 0);
  CHECK((forced.calls == std::vector<std::string>{"connect", "petition", "get", "resign", "disconnect"}));
}

void test_post_handshake_failures_and_deadline() {
  FakeSession consumed;
  consumed.reads = {{Status::io, {}}};
  std::ostringstream output;
  CHECK(exit_code(run_case(consumed, output)) == 6);
  CHECK(output.str().empty());

  FakeClock clock;
  FakeSession deadline;
  deadline.clock = &clock;
  deadline.advance_connect = std::chrono::seconds(31);
  RunOptions options;
  options.now = [&clock] { return clock.now(); };
  CHECK(exit_code(run_case(deadline, output, options)) == 8);
  CHECK((deadline.calls == std::vector<std::string>{"connect", "disconnect"}));
  CHECK(deadline.budgets.front() == std::chrono::seconds(30));

  FakeSession no_fallback_on_transport_error;
  no_fallback_on_transport_error.reads = {{Status::io, {}}};
  CHECK(exit_code(run_case(no_fallback_on_transport_error, output)) == 6);
  CHECK((no_fallback_on_transport_error.calls == std::vector<std::string>{"connect", "get", "disconnect"}));

  FakeSession no_fallback_when_disconnected;
  no_fallback_when_disconnected.reads = {{Status::coap, {}}};
  no_fallback_when_disconnected.disconnect_on_failed_read = true;
  CHECK(exit_code(run_case(no_fallback_when_disconnected, output)) == 6);
  CHECK((no_fallback_when_disconnected.calls == std::vector<std::string>{"connect", "get", "disconnect"}));

  FakeSession connect_timeout;
  connect_timeout.connect_status = Status::timeout;
  CHECK(exit_code(run_case(connect_timeout, output)) == 8);
}

void test_deadline_budget_arithmetic_and_exceptions() {
  FakeClock clock;
  FakeSession budgeted;
  budgeted.clock = &clock;
  budgeted.advance_connect = std::chrono::seconds(12);
  budgeted.advance_timeout_read_by_budget = true;
  budgeted.reads = {{Status::timeout, {}}, {Status::success, {0xaa}}};
  budgeted.petition_elapsed = std::chrono::seconds(3);
  RunOptions options;
  options.now = [&clock] { return clock.now(); };
  std::ostringstream output;
  CHECK(exit_code(run_case(budgeted, output, options)) == 0);
  CHECK(budgeted.budgets.size() == 5);
  CHECK(budgeted.budgets[0] == std::chrono::seconds(30));
  CHECK(budgeted.budgets[1] == std::chrono::seconds(8));
  CHECK(budgeted.budgets[2] == std::chrono::seconds(3));
  CHECK(budgeted.budgets[3] == std::chrono::seconds(6));
  CHECK(budgeted.budgets[4] == std::chrono::seconds(1));
  CHECK(clock.now() <= std::chrono::steady_clock::time_point{} + std::chrono::seconds(30));

  FakeClock overrun_clock;
  FakeSession overrun;
  overrun.clock = &overrun_clock;
  overrun.advance_connect = std::chrono::seconds(12);
  overrun.advance_timeout_read_by_budget = true;
  overrun.reads = {{Status::timeout, {}}, {Status::success, {0xbb}}};
  overrun.petition_elapsed = std::chrono::seconds(4);
  RunOptions overrun_options;
  overrun_options.now = [&overrun_clock] { return overrun_clock.now(); };
  CHECK(exit_code(run_case(overrun, output, overrun_options)) == 0);
  CHECK(overrun.budgets[2] == std::chrono::seconds(3));
  CHECK(overrun.budgets[3] == std::chrono::seconds(5));

  FakeClock exhausted_clock;
  FakeSession exhausted;
  exhausted.clock = &exhausted_clock;
  exhausted.advance_first_read = std::chrono::seconds(29);
  exhausted.reads = {{Status::timeout, {}}};
  RunOptions exhausted_options;
  exhausted_options.now = [&exhausted_clock] { return exhausted_clock.now(); };
  CHECK(exit_code(run_case(exhausted, output, exhausted_options)) == 8);
  CHECK(exhausted.connected_checks == 0);
  CHECK(std::find(exhausted.calls.begin(), exhausted.calls.end(), "petition") == exhausted.calls.end());

  FakeSession throwing;
  throwing.reads = {{Status::coap, {}}};
  throwing.throw_on_read_at = 1;
  CHECK(exit_code(run_case(throwing, output)) == 6);
  CHECK((throwing.calls == std::vector<std::string>{"connect", "get", "petition", "get", "resign", "disconnect"}));
}
}

int main() {
  test_arguments_and_code();
  test_connect_only_success_and_pre_handshake_mapping();
  test_petition_fallback_and_resign_paths();
  test_post_handshake_failures_and_deadline();
  test_deadline_budget_arithmetic_and_exceptions();
  return failures == 0 ? 0 : 1;
}
