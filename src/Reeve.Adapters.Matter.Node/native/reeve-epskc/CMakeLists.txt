cmake_minimum_required(VERSION 3.20)
project(reeve_epskc LANGUAGES C CXX)

option(REEVE_EPSKC_TESTING "Compile the test-only forced-petition environment switch" OFF)
include(FetchContent)
FetchContent_Declare(ot_commissioner
  GIT_REPOSITORY https://github.com/openthread/ot-commissioner.git
  GIT_TAG 448f807e3246c46e5b82e4cdc12a9b0fb2a646ae
  GIT_SHALLOW OFF
  GIT_SUBMODULES third_party/mbedtls/repo third_party/libevent/repo third_party/fmtlib/repo
  GIT_SUBMODULES_RECURSE ON)
set(OT_COMM_APP OFF CACHE BOOL "" FORCE)
set(OT_COMM_CCM OFF CACHE BOOL "" FORCE)
set(OT_COMM_TEST OFF CACHE BOOL "" FORCE)
set(BUILD_SHARED_LIBS OFF CACHE BOOL "" FORCE)
set(CMAKE_POLICY_VERSION_MINIMUM 3.5 CACHE STRING "" FORCE)
FetchContent_MakeAvailable(ot_commissioner)
foreach(mbedtls_target mbedtls mbedx509 mbedcrypto)
  target_compile_options(${mbedtls_target} PRIVATE -Wno-error=array-bounds)
endforeach()

add_executable(reeve-epskc src/main.cpp src/contract.cpp)
target_compile_features(reeve-epskc PRIVATE cxx_std_17)
target_include_directories(reeve-epskc PRIVATE src)
target_link_libraries(reeve-epskc PRIVATE commissioner)
if(REEVE_EPSKC_TESTING)
  target_compile_definitions(reeve-epskc PRIVATE REEVE_EPSKC_TESTING=1)
endif()

add_executable(contract-test tests/contract_test.cpp src/contract.cpp)
target_compile_features(contract-test PRIVATE cxx_std_17)
target_include_directories(contract-test PRIVATE src)
enable_testing()
add_test(NAME contract COMMAND contract-test)
