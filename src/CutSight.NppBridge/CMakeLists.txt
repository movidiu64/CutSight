cmake_minimum_required(VERSION 3.20)
project(CutSightNppBridge LANGUAGES CXX)

# Version from the repository's Directory.Build.props, so the plugin and the viewer always match.
set(CUTSIGHT_VERSION "" CACHE STRING "Version shown by the plugin (read from Directory.Build.props when empty)")
if(CUTSIGHT_VERSION STREQUAL "")
  file(READ "${CMAKE_CURRENT_SOURCE_DIR}/../../Directory.Build.props" _props)
  string(REGEX MATCH "<Version>([^<]+)</Version>" _ "${_props}")
  set(CUTSIGHT_VERSION "${CMAKE_MATCH_1}")
endif()
message(STATUS "CutSight version: ${CUTSIGHT_VERSION}")

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

option(CUTSIGHT_BUILD_TESTS "Build the platform-independent unit tests" ON)

if(WIN32)
  # Notepad++ loads plugins\CutSight\CutSight.dll: the DLL name must match the folder name.
  add_library(CutSight SHARED
    src/Plugin.cpp
    src/BridgeClient.cpp
    src/BridgeClient.h
    src/Json.cpp
    src/Json.h
    src/Texts.h
    src/GCodeStyler.cpp
    src/GCodeStyler.h
    src/GCodeLexer.cpp
    src/GCodeLexer.h
    src/LexerConfig.cpp
    src/resource.h
    src/CutSight.rc)
  # res: where the resource compiler finds the icons named in CutSight.rc
  target_include_directories(CutSight PRIVATE third_party/notepad-plus-plus res)
  target_compile_definitions(CutSight PRIVATE
    UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX
    CUTSIGHT_VERSION="${CUTSIGHT_VERSION}")
  if(MSVC)
    # Static runtime: no Visual C++ redistributable needed next to Notepad++.
    set_property(TARGET CutSight PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
    target_compile_options(CutSight PRIVATE /W4 /permissive- /utf-8)
  endif()
  target_link_libraries(CutSight PRIVATE shell32)
endif()

if(CUTSIGHT_BUILD_TESTS)
  enable_testing()
  add_executable(cutsight_json_tests tests/JsonTests.cpp src/Json.cpp)
  target_include_directories(cutsight_json_tests PRIVATE src)
  if(MSVC)
    target_compile_options(cutsight_json_tests PRIVATE /utf-8)
  endif()
  add_test(NAME json COMMAND cutsight_json_tests)
  add_executable(cutsight_styler_tests tests/StylerTests.cpp src/GCodeStyler.cpp)
  target_include_directories(cutsight_styler_tests PRIVATE src)
  add_test(NAME styler COMMAND cutsight_styler_tests)
  add_executable(cutsight_contrast_tests tests/ContrastTests.cpp)
  target_include_directories(cutsight_contrast_tests PRIVATE src)
  add_test(NAME contrast COMMAND cutsight_contrast_tests)
  add_executable(cutsight_sniff_tests tests/SniffTests.cpp)
  target_include_directories(cutsight_sniff_tests PRIVATE src)
  add_test(NAME sniff COMMAND cutsight_sniff_tests)
  add_executable(cutsight_lexer_tests tests/LexerTests.cpp src/GCodeLexer.cpp src/GCodeStyler.cpp src/LexerConfig.cpp)
  target_include_directories(cutsight_lexer_tests PRIVATE src third_party/notepad-plus-plus)
  add_test(NAME lexer COMMAND cutsight_lexer_tests "${CMAKE_CURRENT_BINARY_DIR}/CutSight.xml")
  add_executable(cutsight_texts_tests tests/TextsTests.cpp src/Json.cpp)
  target_include_directories(cutsight_texts_tests PRIVATE src)
  if(MSVC)
    target_compile_options(cutsight_texts_tests PRIVATE /utf-8)
  endif()
  add_test(NAME texts COMMAND cutsight_texts_tests "${CMAKE_CURRENT_SOURCE_DIR}/src/Plugin.cpp")
endif()
