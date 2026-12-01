# One self-contained datachannel.dll: dependencies (OpenSSL, libjuice, usrsctp, plog) and the C runtime are
# linked statically into it, so the agent ships a single native file that needs only Windows system DLLs.
set(VCPKG_TARGET_ARCHITECTURE x64)
set(VCPKG_CRT_LINKAGE static)
set(VCPKG_LIBRARY_LINKAGE static)
if(PORT STREQUAL "libdatachannel")
    set(VCPKG_LIBRARY_LINKAGE dynamic)
endif()
