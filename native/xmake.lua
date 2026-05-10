target("CS2ServerGUICore")
    set_kind("shared")
    add_files({
        "src/core.cpp",
        "../../CS2ServerGUI/protobufs/generated/netmessages.pb.cc",
        "../../CS2ServerGUI/protobufs/generated/usercmd.pb.cc",
        "../../CS2ServerGUI/protobufs/generated/cs_usercmd.pb.cc",
        "../../CS2ServerGUI/protobufs/generated/network_connection.pb.cc",
        "../../CS2ServerGUI/protobufs/generated/networkbasetypes.pb.cc",
    })
    set_languages("cxx20")
    set_runtimes("MT")
    set_symbols("debug")
    add_defines("COMPILER_MSVC", "COMPILER_MSVC64", "WIN32", "WINDOWS")
    local SDK_PATH = "../vendor/s2sdk"
    local PROTO_PATH = "../../CS2ServerGUI/protobufs/generated"
    add_includedirs({
        SDK_PATH,
        SDK_PATH .. "/public",
        SDK_PATH .. "/public/tier0",
        SDK_PATH .. "/public/tier1",
        SDK_PATH .. "/public/networksystem",
        SDK_PATH .. "/public/engine",
        SDK_PATH .. "/public/mathlib",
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
            SDK_PATH .. "/lib/linux64/libtier0.so",
            SDK_PATH .. "/lib/linux64/tier1.a",
            SDK_PATH .. "/lib/linux64/interfaces.a",
        })
        add_cxflags("-fPIC")
        add_ldflags("-Wl,--exclude-libs,ALL")
    end
