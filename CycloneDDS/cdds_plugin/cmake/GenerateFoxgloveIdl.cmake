set(CDDS_IDL_ROOT "${CMAKE_CURRENT_LIST_DIR}/../idl")
set(CDDS_IDL_NORMALIZE_INCLUDES "${CMAKE_CURRENT_LIST_DIR}/NormalizeIdlcIncludes.cmake")
set(CDDS_HOST_IDLC "" CACHE FILEPATH "Host CycloneDDS IDL compiler (idlc)")

function(cdds_generate_foxglove_idl output_dir sources_out headers_out)
    if(CDDS_HOST_IDLC)
        set(idlc "${CDDS_HOST_IDLC}")
    elseif(TARGET CycloneDDS::idlc AND NOT CMAKE_CROSSCOMPILING)
        set(idlc CycloneDDS::idlc)
    else()
        find_program(cdds_host_idlc NAMES idlc NO_CMAKE_FIND_ROOT_PATH)
        if(NOT cdds_host_idlc)
            message(FATAL_ERROR "Set CDDS_HOST_IDLC to a host CycloneDDS idlc executable.")
        endif()
        set(idlc "${cdds_host_idlc}")
    endif()

    get_filename_component(idl_root "${CDDS_IDL_ROOT}" ABSOLUTE)
    file(GLOB foxglove_idl CONFIGURE_DEPENDS
        "${idl_root}/foxglove_msgs/msg/dds_/*_.idl")
    set(existing_idl
        builtin_interfaces/msg/dds_/Time_.idl
        geometry_msgs/msg/dds_/Point_.idl
        geometry_msgs/msg/dds_/Pose_.idl
        geometry_msgs/msg/dds_/Quaternion_.idl
        geometry_msgs/msg/dds_/Vector3_.idl)
    list(TRANSFORM existing_idl PREPEND "${idl_root}/")
    set(inputs "${idl_root}/builtin_interfaces/msg/dds_/Duration_.idl" ${foxglove_idl})
    set(dependencies ${inputs} ${existing_idl})
    # The plugin already builds the standard messages from checked-in C sources.
    if("WITH_STANDARD_TYPES" IN_LIST ARGN)
        list(APPEND inputs ${existing_idl})
    endif()

    set(sources)
    set(headers)
    foreach(input IN LISTS inputs)
        file(RELATIVE_PATH relative "${idl_root}" "${input}")
        string(REGEX REPLACE "\\.idl$" "" base "${output_dir}/${relative}")
        get_filename_component(output_parent "${base}" DIRECTORY)
        add_custom_command(OUTPUT "${base}.c" "${base}.h"
            COMMAND "${CMAKE_COMMAND}" -E make_directory "${output_parent}"
            COMMAND ${idlc} -f case-sensitive -x final -n false
                -I "${idl_root}" -b "${idl_root}" -o "${output_dir}" "${input}"
            COMMAND "${CMAKE_COMMAND}" "-DHEADER=${base}.h" -P "${CDDS_IDL_NORMALIZE_INCLUDES}"
            DEPENDS ${idlc} ${dependencies} "${CDDS_IDL_NORMALIZE_INCLUDES}"
            COMMENT "Compiling ${relative}" VERBATIM)
        list(APPEND sources "${base}.c")
        list(APPEND headers "${base}.h")
    endforeach()
    set(${sources_out} "${sources}" PARENT_SCOPE)
    set(${headers_out} "${headers}" PARENT_SCOPE)
endfunction()
