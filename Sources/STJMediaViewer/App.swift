import AppKit
import STJCore
import SwiftUI

@main
struct STJMediaViewerApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @StateObject private var settings = SettingsStore.shared
    @StateObject private var model = LibraryModel()
    @StateObject private var localSend = LocalSendService(settings: SettingsStore.shared)

    var body: some Scene {
        WindowGroup("STJ Media Viewer") {
            RootView()
                .environmentObject(model)
                .environmentObject(settings)
                .environmentObject(localSend)
                .preferredColorScheme(settings.appearance.colorScheme)
                .frame(minWidth: 1100, minHeight: 680)
                .task {
                    KeyMonitor.shared.install(model: model)
                    localSend.onImport = { [weak model] request in
                        model?.importLocalSendFiles(request)
                    }
                    if settings.localSendStartOnLaunch || UserDefaults.standard.bool(forKey: "localSendOnLaunch") {
                        localSend.start()
                    }
                    await model.startIfNeeded()
                }
        }
        .defaultSize(width: 1320, height: 840)
        .commands {
            AppCommands(model: model, settings: settings)
        }

        Settings {
            SettingsView()
                .environmentObject(settings)
                .environmentObject(model)
                .environmentObject(localSend)
        }
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationWillFinishLaunching(_ notification: Notification) {
        // 关闭系统窗口标签页（macOS 自带的「窗口标签」会把多个窗口合成顶部胶囊，与单窗口浏览模式不一致）。
        NSWindow.allowsAutomaticWindowTabbing = false
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.regular)
        // 记住主窗口位置与大小（P0「窗口恢复」）。
        DispatchQueue.main.async {
            NSApp.windows
                .first { $0.title == "STJ Media Viewer" }?
                .setFrameAutosaveName("STJMainWindow")
        }
        NSApp.activate(ignoringOtherApps: true)
        AppLog.info("应用启动：STJ Media Viewer \(Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev")，macOS \(ProcessInfo.processInfo.operatingSystemVersionString)")
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        true
    }

    func applicationWillTerminate(_ notification: Notification) {
        AppLog.info("应用退出")
    }
}

extension AppearanceMode {
    var colorScheme: ColorScheme? {
        switch self {
        case .system: return nil
        case .light: return .light
        case .dark: return .dark
        }
    }
}