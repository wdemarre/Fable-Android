// librefii_gpu_driver.so: a Vulkan driver the player installed, loaded through libadrenotools
// (docs/android.md, "GPU driver").
//
// Godot's Vulkan context asks refii_gpu_driver_open for vkGetInstanceProcAddr before it loads the
// system libvulkan.so (tools/android/godot-patches/0018-android-custom-vulkan-driver.diff). A null
// answer keeps Godot's own path: the phone's driver.
//
// The launcher (Godot/src/android/AndroidGpuDriver.cs) keeps the driver in <user>/gpu-driver/:
//   current/   the installed driver's files (meta.json and its library)
//   active     the library's file name, when the installed driver is chosen
//   launching  written here before the driver is opened; the game removes it once it has drawn
//              for a few seconds (AndroidGpuDriver.ConfirmStarted)
//   failed     the library's name, when a start with it never got that far: the next start found
//              `launching` still there, so the driver is set aside and the phone's is used
#include <adrenotools/driver.h>

#include <android/log.h>
#include <dlfcn.h>

#include <cstdio>
#include <filesystem>
#include <fstream>
#include <string>
#include <system_error>

namespace {

namespace fs = std::filesystem;

constexpr const char *kTag = "refii-gpu-driver";

// A macro, so the format stays a literal at every call (-Werror=format-security).
#define REFII_GPU_DRIVER_LOG(priority, ...) __android_log_print(priority, kTag, __VA_ARGS__)

std::string ReadLine(const fs::path &path) {
    std::ifstream stream(path);
    std::string line;
    std::getline(stream, line);
    while (!line.empty() && (line.back() == '\r' || line.back() == ' ' || line.back() == '\n')) {
        line.pop_back();
    }
    return line;
}

bool WriteLine(const fs::path &path, const std::string &line) {
    std::FILE *file = std::fopen(path.c_str(), "w");
    if (!file) {
        return false;
    }
    std::fputs(line.c_str(), file);
    std::fputc('\n', file);
    std::fflush(file);
    return std::fclose(file) == 0;
}

// A library file name inside current/, never a path.
bool SafeLibraryName(const std::string &name) {
    return !name.empty() && name.size() < 128 && name.find('/') == std::string::npos && name != "." &&
           name != ".." && name.size() > 3 && name.compare(name.size() - 3, 3, ".so") == 0;
}

// The folder this library was extracted to: the app's nativeLibraryDir, where the hooks are.
std::string NativeLibraryDirectory() {
    Dl_info info{};
    if (!dladdr(reinterpret_cast<void *>(&NativeLibraryDirectory), &info) || !info.dli_fname) {
        return {};
    }
    std::string directory = fs::path(info.dli_fname).parent_path().string();
    // Libraries read straight from the APK (path "base.apk!/lib/...") leave the hooks unreachable.
    if (directory.empty() || directory.find('!') != std::string::npos) {
        return {};
    }
    return directory + "/";
}

// Sets the chosen driver aside so the next start uses the phone's, and says why in failed.
void SetAside(const fs::path &root, const std::string &name, const char *reason) {
    std::error_code error;
    fs::remove(root / "active", error);
    fs::remove(root / "launching", error);
    WriteLine(root / "failed", name);
    REFII_GPU_DRIVER_LOG(ANDROID_LOG_WARN, "%s: %s; using the phone's driver", name.c_str(), reason);
}

}  // namespace

extern "C" __attribute__((visibility("default"))) void *refii_gpu_driver_open(const char *user_dir) {
    if (!user_dir || !*user_dir) {
        return nullptr;
    }
    std::error_code error;
    const fs::path root = fs::path(user_dir) / "gpu-driver";
    const fs::path active = root / "active";
    if (!fs::is_regular_file(active, error)) {
        return nullptr;
    }
    const std::string name = ReadLine(active);
    if (fs::exists(root / "launching", error)) {
        SetAside(root, name, "the last start with this driver did not finish");
        return nullptr;
    }
    if (!SafeLibraryName(name) || !fs::is_regular_file(root / "current" / name, error)) {
        SetAside(root, name, "the driver's library is missing");
        return nullptr;
    }
    const std::string hooks = NativeLibraryDirectory();
    if (hooks.empty()) {
        REFII_GPU_DRIVER_LOG(ANDROID_LOG_WARN, "native libraries are not extracted; using the phone's driver");
        return nullptr;
    }
    if (!WriteLine(root / "launching", name)) {
        REFII_GPU_DRIVER_LOG(ANDROID_LOG_WARN, "cannot write %s/launching; using the phone's driver", root.c_str());
        return nullptr;
    }
    const std::string driver_dir = (root / "current").string() + "/";
    void *vulkan = adrenotools_open_libvulkan(RTLD_NOW | RTLD_LOCAL, ADRENOTOOLS_DRIVER_CUSTOM, nullptr,
                                              hooks.c_str(), driver_dir.c_str(), name.c_str(), nullptr, nullptr);
    if (!vulkan) {
        SetAside(root, name, "libadrenotools could not load it");
        return nullptr;
    }
    void *get_instance_proc_addr = dlsym(vulkan, "vkGetInstanceProcAddr");
    if (!get_instance_proc_addr) {
        SetAside(root, name, "it has no vkGetInstanceProcAddr");
        return nullptr;
    }
    REFII_GPU_DRIVER_LOG(ANDROID_LOG_INFO, "loaded the custom Vulkan driver %s%s", driver_dir.c_str(), name.c_str());
    return get_instance_proc_addr;
}
