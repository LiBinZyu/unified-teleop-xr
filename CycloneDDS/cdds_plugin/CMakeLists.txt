cmake_minimum_required(VERSION 3.16)
project(cdds_plugin LANGUAGES C CXX)

set(CMAKE_C_STANDARD 99)
set(CMAKE_CXX_STANDARD 14)

if(NOT CycloneDDS_DIR)
    if(WIN32)
        set(CycloneDDS_DIR "D:/apex_teleop/km_apex_openxr/cyclonedds/install/lib/cmake/CycloneDDS")
    elseif(ANDROID)
        set(CycloneDDS_DIR "D:/apex_teleop/km_apex_openxr/cyclonedds/install_android_arm64/lib/cmake/CycloneDDS")
    endif()
endif()

find_package(CycloneDDS REQUIRED)

include(cmake/GenerateFoxgloveIdl.cmake)
include(src/foxglove_scene/cmake/SceneSources.cmake)
set(foxglove_generated "${CMAKE_CURRENT_BINARY_DIR}/generated")
cdds_generate_foxglove_idl("${foxglove_generated}" foxglove_sources foxglove_headers)

include_directories(
    include
    generated
    "${foxglove_generated}"
)

file(GLOB_RECURSE GENERATED_SOURCES "generated/*.c")

add_library(cdds_plugin SHARED
    src/cdds_plugin.c
    src/cdds_runtime.cpp
    src/foxglove_scene/cdds_scene.cpp
    ${foxglove_transport_source}
    ${foxglove_scene_sources}
    ${GENERATED_SOURCES}
    ${foxglove_sources}
    ${foxglove_headers}
)
find_package(Threads REQUIRED)
target_compile_features(cdds_plugin PRIVATE cxx_std_17)
target_include_directories(cdds_plugin PRIVATE src)
target_link_libraries(cdds_plugin PRIVATE Threads::Threads)

if(WIN32)
    target_link_libraries(cdds_plugin PRIVATE
        CycloneDDS::ddsc
        ws2_32
        iphlpapi
        bcrypt
    )

    add_executable(test_publish
        test/test_publish.c
    )
    target_link_libraries(test_publish PRIVATE
        cdds_plugin
    )
elseif(ANDROID)
    # Windows Ninja can invoke clang++ by its 8.3 name, which loses the C++ driver mode.
    target_link_options(cdds_plugin PRIVATE --driver-mode=g++)
    target_link_libraries(cdds_plugin PRIVATE
        CycloneDDS::ddsc
        log
    )
else()
    target_link_libraries(cdds_plugin PRIVATE
        CycloneDDS::ddsc
    )
endif()

include(CTest)
if(BUILD_TESTING AND NOT ANDROID)
    add_executable(test_arrays test/test_arrays.c)
    target_link_libraries(test_arrays PRIVATE cdds_plugin CycloneDDS::ddsc)
    if(WIN32)
        add_custom_command(TARGET test_arrays POST_BUILD
            COMMAND ${CMAKE_COMMAND} -E copy_if_different
                $<TARGET_FILE:CycloneDDS::ddsc> $<TARGET_FILE_DIR:test_arrays>)
    endif()
    add_test(NAME arrays_and_raw_ownership COMMAND test_arrays)
endif()
