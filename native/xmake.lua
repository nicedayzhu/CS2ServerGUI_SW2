target("CS2ServerGUICore")
    set_kind("shared")
    set_languages("cxx20")
    set_runtimes("MT")
    add_defines("COMPILER_MSVC", "COMPILER_MSVC64", "WIN32", "WINDOWS", "NOMINMAX")
    local SDK_PATH = "../vendor/s2sdk"
    local PROTO_PATH = "protobufs"
    add_files({
        "src/core.cpp",
        "protobufs/netmessages.pb.cc",
        "protobufs/usercmd.pb.cc",
        "protobufs/cs_usercmd.pb.cc",
        "protobufs/network_connection.pb.cc",
        "protobufs/networkbasetypes.pb.cc",
        SDK_PATH .. "/public/tier1/convar.cpp",
        SDK_PATH .. "/public/tier1/tier1.cpp",
        SDK_PATH .. "/public/tier1/bitbuf.cpp",
        SDK_PATH .. "/public/tier0/memoverride.cpp",
    })
    add_includedirs({
        SDK_PATH .. "/public",
        SDK_PATH .. "/public/mathlib",
        SDK_PATH .. "/public/tier0",
        SDK_PATH .. "/public/tier1",
        SDK_PATH .. "/public/networksystem",
        SDK_PATH .. "/public/schemasystem",
        SDK_PATH .. "/public/entity2",
        SDK_PATH .. "/game/shared",
        SDK_PATH .. "/thirdparty/protobuf-3.21.8/src",
        PROTO_PATH,
    })
    if is_plat("windows") then
        add_linkdirs({ SDK_PATH .. "/lib/public/win64" })
        add_links({
            SDK_PATH .. "/lib/public/win64/2015/libprotobuf.lib",
            SDK_PATH .. "/lib/public/win64/tier0.lib",
            SDK_PATH .. "/lib/public/win64/tier1.lib",
            SDK_PATH .. "/lib/public/win64/interfaces.lib",
        })
    else
        add_linkdirs({ SDK_PATH .. "/lib/linux64" })
        add_links({
            SDK_PATH .. "/lib/linux64/release/libprotobuf.a",
            SDK_PATH .. "/lib/linux64/tier1.a",
            SDK_PATH .. "/lib/linux64/interfaces.a",
        })
        add_cxflags("-fPIC")
        add_ldflags("-Wl,--exclude-libs,ALL")
    end
