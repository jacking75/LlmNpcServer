cmake_minimum_required(VERSION 3.16)
project(npc_sidecar VERSION 2.0.0 LANGUAGES CXX)

# 헤더 온리다. 게임 쪽 CMake 에서는 add_subdirectory 한 뒤 npc::sidecar 만 링크한다.
add_library(npc_sidecar INTERFACE)
add_library(npc::sidecar ALIAS npc_sidecar)
target_include_directories(npc_sidecar INTERFACE ${CMAKE_CURRENT_SOURCE_DIR}/include)
target_compile_features(npc_sidecar INTERFACE cxx_std_17)
if(WIN32)
  target_link_libraries(npc_sidecar INTERFACE ws2_32)
endif()

if(CMAKE_SOURCE_DIR STREQUAL CMAKE_CURRENT_SOURCE_DIR)
  enable_testing()

  add_executable(mini_gs examples/mini_gs.cpp)
  add_executable(npc_golden tests/golden.cpp)
  foreach(target mini_gs npc_golden)
    target_link_libraries(${target} PRIVATE npc::sidecar)
    if(MSVC)
      target_compile_options(${target} PRIVATE /W4 /utf-8)
    else()
      target_compile_options(${target} PRIVATE -Wall -Wextra)
    endif()
  endforeach()

  add_test(NAME golden COMMAND npc_golden ${CMAKE_CURRENT_SOURCE_DIR}/../../docs/schema/wire/vectors_v2)
endif()
