# One self-contained datachannel.dll: dependencies (OpenSSL, libjuice, usrsctp, plog) and the C runtime are
# linked statically into it, so the agent ships a single native file that needs only Windows system DLLs.
set(VCPKG_TARGET_ARCHITECTURE x64)
set(VCPKG_CRT_LINKAGE static)
set(VCPKG_LIBRARY_LINKAGE static)
if(PORT STREQUAL "libdatachannel")
    set(VCPKG_LIBRARY_LINKAGE dynamic)
endif()
# Release only: the agent ships the release DLL, and this halves the build time.
set(VCPKG_BUILD_TYPE release)
if(PORT STREQUAL "libdatachannel")
    # Static libjuice calls BCryptGenRandom, but libdatachannel's link line does not name bcrypt.lib.
    set(VCPKG_LINKER_FLAGS "bcrypt.lib")
endif()
