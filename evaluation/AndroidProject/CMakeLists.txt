cmake_minimum_required(VERSION 3.22.1)
project(AndroidProjectFixture LANGUAGES CXX)
add_library(fixture SHARED fixture.cpp)
set_target_properties(fixture PROPERTIES OUTPUT_NAME windaot_app
    CXX_STANDARD 11 CXX_STANDARD_REQUIRED ON CXX_EXTENSIONS OFF)
