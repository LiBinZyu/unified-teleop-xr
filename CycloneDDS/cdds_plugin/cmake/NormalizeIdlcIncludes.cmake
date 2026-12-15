# Windows idlc may emit backslashes in the dependency headers' paths.
file(READ "${HEADER}" original)
string(REPLACE [[\msg\dds_\]] "/msg/dds_/" normalized "${original}")
if(NOT normalized STREQUAL original)
    file(WRITE "${HEADER}" "${normalized}")
endif()
