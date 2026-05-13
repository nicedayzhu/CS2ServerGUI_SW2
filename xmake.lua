set_runtimes("MT")
add_rules("mode.debug", "mode.release")

local SDK_PATH = "native/vendor/s2sdk"

target("CS2ServerGUISW2")
    set_kind("shared")
    set_symbols("debug")
    add_cxflags("/Zi", "/Od", "/EHa")

    add_files("native/src/core.cpp")
    add_headerfiles("native/src/*.h")

    add_files({
        "native/protobufs/netmessages.pb.cc",
        "native/protobufs/usercmd.pb.cc",
        "native/protobufs/cs_usercmd.pb.cc",
        "native/protobufs/networkbasetypes.pb.cc",
        "native/protobufs/network_connection.pb.cc",
        "native/protobufs/source2_steam_stats.pb.cc",
    })

    add_links({
        SDK_PATH.."/lib/public/win64/2015/libprotobuf.lib",
        SDK_PATH.."/lib/public/win64/tier0.lib",
        SDK_PATH.."/lib/public/win64/tier1.lib",
        SDK_PATH.."/lib/public/win64/interfaces.lib",
        "ole32",
    })

    add_includedirs({
        "native/src",
        "native/protobufs",
        SDK_PATH,
        SDK_PATH.."/thirdparty/protobuf-3.21.8/src",
        SDK_PATH.."/public",
        SDK_PATH.."/public/engine",
        SDK_PATH.."/public/tier0",
        SDK_PATH.."/public/tier1",
        SDK_PATH.."/public/entity2",
        SDK_PATH.."/public/game/server",
        SDK_PATH.."/public/mathlib",
        SDK_PATH.."/public/networksystem",
        SDK_PATH.."/game/shared",
        SDK_PATH.."/game/server",
    })

    add_defines({
        "COMPILER_MSVC",
        "COMPILER_MSVC64",
        "PLATFORM_64BITS",
        "X64BITS",
        "WIN32",
        "WINDOWS",
        "CRT_SECURE_NO_WARNINGS",
        "CRT_SECURE_NO_DEPRECATE",
        "CRT_NONSTDC_NO_DEPRECATE",
        "_MBCS",
    })

    set_languages("cxx20")
