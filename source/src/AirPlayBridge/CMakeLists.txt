cmake_minimum_required(VERSION 3.20)
project(MultiTunnelDLAirPlayBridge LANGUAGES C CXX)

if(NOT WIN32 OR NOT MINGW)
    message(FATAL_ERROR "AirPlayBridge uses the Windows MinGW-compatible UxPlay library.")
endif()
set(UXPLAY_SOURCE "" CACHE PATH "Existing UxPlay source checkout")
if(NOT EXISTS "${UXPLAY_SOURCE}/lib/raop.h")
    message(FATAL_ERROR "Select the existing UxPlay source checkout.")
endif()
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(NO_MARCH_NATIVE ON)

# The helper uses only the protocol library. There is no UxPlay GUI,
# GStreamer renderer, or operating-system Bonjour registration.
add_library(dnssd STATIC bridge_dnssd.cpp)
target_include_directories(dnssd PRIVATE "${UXPLAY_SOURCE}/lib")
add_subdirectory("${UXPLAY_SOURCE}/lib/llhttp" llhttp)
add_subdirectory("${UXPLAY_SOURCE}/lib/playfair" playfair)
add_subdirectory("${UXPLAY_SOURCE}/lib/fairplay_v2" fairplay_v2)
add_subdirectory("${UXPLAY_SOURCE}/lib" airplay)
get_target_property(airplay_sources airplay SOURCES)
list(FILTER airplay_sources EXCLUDE REGEX "(^|[/\\\\])dnssd\\.c$")
set_property(TARGET airplay PROPERTY SOURCES "${airplay_sources}")
target_compile_options(airplay PRIVATE -include "${CMAKE_CURRENT_SOURCE_DIR}/scope.h")

add_executable(MultiTunnelDL.AirPlayBridge bridge.cpp scope.c)
target_include_directories(MultiTunnelDL.AirPlayBridge PRIVATE "${UXPLAY_SOURCE}/lib")
target_compile_definitions(MultiTunnelDL.AirPlayBridge PRIVATE WIN32_LEAN_AND_MEAN _WIN32_WINNT=0x0A00)
target_link_libraries(MultiTunnelDL.AirPlayBridge PRIVATE airplay dnssd ws2_32 iphlpapi)
target_link_options(MultiTunnelDL.AirPlayBridge PRIVATE -municode)

