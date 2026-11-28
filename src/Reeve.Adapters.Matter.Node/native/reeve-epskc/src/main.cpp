#include "contract.hpp"
#include <commissioner/commissioner.hpp>
#include <commissioner/error.hpp>
#include <algorithm>
#include <array>
#include <chrono>
#include <cstdlib>
#include <csignal>
#include <cstring>
#include <future>
#include <iostream>
#include <memory>
#include <string>
#include <sys/prctl.h>
#include <sys/resource.h>
#include <unistd.h>

using namespace ot::commissioner;
namespace {
void deadline(int) { _exit(reeve_epskc::exit_code(reeve_epskc::Outcome::timeout)); }
bool protect_secrets() {
  const rlimit no_core{0, 0};
  return setrlimit(RLIMIT_CORE, &no_core) == 0 && prctl(PR_SET_DUMPABLE, 0) == 0;
}
struct ConfigKeyWiper {
  ByteArray &key;
  ~ConfigKeyWiper() { if (!key.empty()) ::explicit_bzero(key.data(), key.size()); }
};
reeve_epskc::Status status_of(const Error &error) {
  if (error == ErrorCode::kNone) return reeve_epskc::Status::success;
  if (error == ErrorCode::kSecurity) return reeve_epskc::Status::security;
  if (error == ErrorCode::kIOError || error == ErrorCode::kIOBusy) return reeve_epskc::Status::io;
  if (error == ErrorCode::kTimeout) return reeve_epskc::Status::timeout;
  if (error == ErrorCode::kCoapError) return reeve_epskc::Status::coap;
  if (error == ErrorCode::kRejected) return reeve_epskc::Status::rejected;
  return reeve_epskc::Status::other;
}

class CommissionerSession final : public reeve_epskc::Session {
public:
  using ReadResult = reeve_epskc::ReadResult;
  using Status = reeve_epskc::Status;
  explicit CommissionerSession(std::shared_ptr<Commissioner> commissioner)
      : commissioner_(std::move(commissioner)) {}

  Status connect(const reeve_epskc::Arguments &args, Milliseconds budget) override {
    auto promise = std::make_shared<std::promise<Error>>();
    auto future = promise->get_future();
    commissioner_->Connect([promise](Error error) { promise->set_value(error); }, args.address, args.port);
    if (future.wait_for(budget) != std::future_status::ready) {
      commissioner_->CancelRequests();
      commissioner_->Disconnect();
      connected_ = false;
      return Status::timeout;
    }
    const auto status = status_of(future.get());
    connected_ = status == Status::success;
    return status;
  }

  bool connected() const override { return connected_; }

  ReadResult get_active(Milliseconds budget) override {
    auto promise = std::make_shared<std::promise<ReadResult>>();
    auto future = promise->get_future();
    commissioner_->GetRawActiveDataset([promise](const ByteArray *bytes, Error error) {
      ReadResult result;
      result.status = status_of(error);
      if (error == ErrorCode::kNone && bytes != nullptr) result.bytes.assign(bytes->begin(), bytes->end());
      promise->set_value(std::move(result));
    }, 0);
    if (future.wait_for(budget) != std::future_status::ready) {
      commissioner_->CancelRequests();
      return {Status::timeout, {}};
    }
    auto result = future.get();
    if (result.status == Status::io || result.status == Status::security) connected_ = false;
    return result;
  }

  Status petition(Milliseconds budget) override {
    auto promise = std::make_shared<std::promise<Error>>();
    auto future = promise->get_future();
    commissioner_->Petition([promise](const std::string *, Error error) { promise->set_value(error); }, address_, port_);
    if (future.wait_for(budget) != std::future_status::ready) {
      commissioner_->CancelRequests();
      return Status::timeout;
    }
    return status_of(future.get());
  }

  void resign(Milliseconds budget) override {
    auto promise = std::make_shared<std::promise<Error>>();
    auto future = promise->get_future();
    commissioner_->Resign([promise](Error error) { promise->set_value(error); });
    (void)future.wait_for(budget);
  }

  void set_endpoint(const reeve_epskc::Arguments &args) { address_ = args.address; port_ = args.port; }
  void disconnect() override { commissioner_->Disconnect(); connected_ = false; }

private:
  std::shared_ptr<Commissioner> commissioner_;
  std::string address_;
  uint16_t port_ = 0;
  bool connected_ = false;
};

int main_impl(int argc, char **argv) {
  if (!protect_secrets()) return reeve_epskc::exit_code(reeve_epskc::Outcome::internal);
  std::vector<std::string> args;
  for (int i = 0; i < argc; ++i) args.emplace_back(argv[i]);
  reeve_epskc::Arguments parsed;
  if (!reeve_epskc::parse_arguments(args, parsed)) return reeve_epskc::exit_code(reeve_epskc::Outcome::usage);
  reeve_epskc::SecretCode code;
  if (!reeve_epskc::read_code(STDIN_FILENO, code)) return reeve_epskc::exit_code(reeve_epskc::Outcome::usage);

  Config config;
  config.mPSKc.assign(code.bytes.begin(), code.bytes.begin() + code.size);
  ConfigKeyWiper wipe_config_key{config.mPSKc};
  config.mEnableCcm = false;
  config.mLogger.reset();
  config.mEnableDtlsDebugLogging = false;
  CommissionerHandler handler;
  auto commissioner = Commissioner::Create(handler);
  if (!commissioner) {
    ::explicit_bzero(config.mPSKc.data(), config.mPSKc.size());
    return reeve_epskc::exit_code(reeve_epskc::Outcome::internal);
  }
  const Error init_error = commissioner->Init(config);
  ::explicit_bzero(config.mPSKc.data(), config.mPSKc.size());
  code.clear();
  if (init_error != ErrorCode::kNone) return reeve_epskc::exit_code(reeve_epskc::Outcome::internal);
  CommissionerSession session(std::move(commissioner));
  session.set_endpoint(parsed);
  reeve_epskc::RunOptions options;
#ifdef REEVE_EPSKC_TESTING
  const char *force = std::getenv("REEVE_EPSKC_TEST_FORCE_PETITION");
  options.force_petition = force != nullptr && std::string(force) == "1";
#endif
  return reeve_epskc::exit_code(reeve_epskc::run(session, parsed, std::cout, options));
}
}

int main(int argc, char **argv) {
  struct sigaction action{};
  action.sa_handler = deadline;
  sigemptyset(&action.sa_mask);
  sigaction(SIGALRM, &action, nullptr);
  alarm(30);
  const int result = main_impl(argc, argv);
  std::cout.flush();
  alarm(0);
  return std::cout ? result : reeve_epskc::exit_code(reeve_epskc::Outcome::internal);
}
