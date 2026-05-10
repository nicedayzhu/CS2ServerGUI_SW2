target("CS2ServerGUICore")
    set_kind("shared")
    add_files("src/core.cpp")
    set_languages("cxx20")
    set_runtimes("MT")
    set_symbols("debug")
    add_defines("COMPILER_MSVC", "COMPILER_MSVC64", "WIN32", "WINDOWS")
    local SDK_PATH = "../vendor/s2sdk"
    add_includedirs({
        SDK_PATH,
        SDK_PATH .. "/public",
        SDK_PATH .. "/public/tier0",
        SDK_PATH .. "/public/tier1",
        SDK_PATH .. "/public/networksystem",
        SDK_PATH .. "/public/engine",
        SDK_PATH .. "/public/mathlib",
        SDK_PATH .. "/thirdparty/protobuf-3.21.8/src",
    })
    add_linkdirs({
        SDK_PATH .. "/lib/public/win64",
    })
    add_links({
        SDK_PATH .. "/lib/public/win64/2015/libprotobuf.lib",
        SDK_PATH .. "/lib/public/win64/tier0.lib",
        SDK_PATH .. "/lib/public/win64/tier1.lib",
        SDK_PATH .. "/lib/public/win64/interfaces.lib",
    })
