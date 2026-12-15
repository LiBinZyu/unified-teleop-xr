cmake_minimum_required(VERSION 3.18)
project(FoxgloveDDS VERSION 0.1.0 LANGUAGES C)

include(GNUInstallDirs)
include(CMakePackageConfigHelpers)

option(FOXGLOVE_DDS_BUILD_SCENE "Build the C++ scene SDK" ON)
option(FOXGLOVE_DDS_BUILD_EXAMPLES "Build the DDS scene example" OFF)
find_package(CycloneDDS 0.10.4 CONFIG REQUIRED)

include(../../cmake/GenerateFoxgloveIdl.cmake)
include(cmake/SceneSources.cmake)
set(plugin_include "${CMAKE_CURRENT_SOURCE_DIR}/../../include")
set(FOXGLOVE_DDS_IDLC "" CACHE FILEPATH "Host CycloneDDS IDL compiler (idlc)")
if(FOXGLOVE_DDS_IDLC)
    set(CDDS_HOST_IDLC "${FOXGLOVE_DDS_IDLC}")
endif()
set(schema_generated "${CMAKE_CURRENT_BINARY_DIR}/generated")
cdds_generate_foxglove_idl("${schema_generated}" schema_sources schema_headers WITH_STANDARD_TYPES)

add_library(foxglove_dds STATIC ${foxglove_transport_source} ${schema_sources} ${schema_headers})
add_library(FoxgloveDDS::transport ALIAS foxglove_dds)
set_target_properties(foxglove_dds PROPERTIES EXPORT_NAME transport POSITION_INDEPENDENT_CODE ON)
target_compile_features(foxglove_dds PUBLIC c_std_99)
target_link_libraries(foxglove_dds PUBLIC CycloneDDS::ddsc)
target_include_directories(foxglove_dds PUBLIC
    "$<BUILD_INTERFACE:${plugin_include}>"
    "$<BUILD_INTERFACE:${schema_generated}>"
    "$<INSTALL_INTERFACE:${CMAKE_INSTALL_INCLUDEDIR}>")
install(TARGETS foxglove_dds EXPORT FoxgloveDDSTargets ARCHIVE DESTINATION ${CMAKE_INSTALL_LIBDIR})
install(FILES "${plugin_include}/foxglove_dds/transport.h" DESTINATION ${CMAKE_INSTALL_INCLUDEDIR}/foxglove_dds)
foreach(header IN LISTS schema_headers)
    file(RELATIVE_PATH relative "${schema_generated}" "${header}")
    get_filename_component(header_dir "${relative}" DIRECTORY)
    install(FILES "${header}" DESTINATION "${CMAKE_INSTALL_INCLUDEDIR}/${header_dir}")
endforeach()
install(FILES ../../idl/foxglove_msgs/LICENSE
    DESTINATION ${CMAKE_INSTALL_DATADIR}/FoxgloveDDS RENAME Foxglove-SDK-LICENSE)

if(FOXGLOVE_DDS_BUILD_SCENE)
    enable_language(CXX)
    find_package(Threads REQUIRED)
    add_library(foxglove_scene STATIC ${foxglove_scene_sources})
    add_library(FoxgloveDDS::scene ALIAS foxglove_scene)
    set_target_properties(foxglove_scene PROPERTIES EXPORT_NAME scene POSITION_INDEPENDENT_CODE ON)
    target_compile_features(foxglove_scene PUBLIC cxx_std_17)
    target_link_libraries(foxglove_scene PUBLIC FoxgloveDDS::transport PRIVATE Threads::Threads)
    install(TARGETS foxglove_scene EXPORT FoxgloveDDSTargets ARCHIVE DESTINATION ${CMAKE_INSTALL_LIBDIR})
    install(FILES "${plugin_include}/foxglove_dds/scene.hpp" DESTINATION ${CMAKE_INSTALL_INCLUDEDIR}/foxglove_dds)
endif()

set(package_dir ${CMAKE_INSTALL_LIBDIR}/cmake/FoxgloveDDS)
configure_package_config_file(cmake/FoxgloveDDSConfig.cmake.in
    "${CMAKE_CURRENT_BINARY_DIR}/FoxgloveDDSConfig.cmake" INSTALL_DESTINATION ${package_dir})
write_basic_package_version_file("${CMAKE_CURRENT_BINARY_DIR}/FoxgloveDDSConfigVersion.cmake"
    COMPATIBILITY SameMinorVersion)
install(EXPORT FoxgloveDDSTargets NAMESPACE FoxgloveDDS:: DESTINATION ${package_dir})
install(FILES "${CMAKE_CURRENT_BINARY_DIR}/FoxgloveDDSConfig.cmake"
    "${CMAKE_CURRENT_BINARY_DIR}/FoxgloveDDSConfigVersion.cmake" DESTINATION ${package_dir})

if(FOXGLOVE_DDS_BUILD_EXAMPLES)
    if(NOT FOXGLOVE_DDS_BUILD_SCENE)
        message(FATAL_ERROR "FOXGLOVE_DDS_BUILD_EXAMPLES requires FOXGLOVE_DDS_BUILD_SCENE")
    endif()
    add_executable(foxglove_scene_example examples/scene.cpp)
    target_link_libraries(foxglove_scene_example PRIVATE FoxgloveDDS::scene)
endif()

include(CTest)
if(BUILD_TESTING AND FOXGLOVE_DDS_BUILD_SCENE AND NOT CMAKE_CROSSCOMPILING)
    add_executable(foxglove_scene_tests tests/scene_tests.cpp)
    target_link_libraries(foxglove_scene_tests PRIVATE FoxgloveDDS::scene)
    foreach(mode IN ITEMS state dds_loopback)
        set(test_name foxglove_scene_${mode})
        if(WIN32)
            add_test(NAME ${test_name} COMMAND "${CMAKE_COMMAND}" -E env
                "PATH=$<TARGET_FILE_DIR:CycloneDDS::ddsc>;$ENV{PATH}" "$<TARGET_FILE:foxglove_scene_tests>" ${mode})
        else()
            add_test(NAME ${test_name} COMMAND foxglove_scene_tests ${mode})
        endif()
        set_tests_properties(${test_name} PROPERTIES TIMEOUT 20)
    endforeach()
endif()
