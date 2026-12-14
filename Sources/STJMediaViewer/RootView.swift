import AppKit
import STJCore
import SwiftUI
import UniformTypeIdentifiers

struct RootView: View {
    @EnvironmentObject private var model: LibraryModel
    @EnvironmentObject private var settings: SettingsStore
    @EnvironmentObject private var localSend: LocalSendService
    @Environment(\.openSettings) private var openSettings

    private var inspectorBinding: Binding<Bool> {
        Binding(get: { settings.showsInspector },
                set: { settings.showsInspector = $0 })
    }

    var body: some View {
        ZStack {
            splitView
            if let asset = model.previewAsset {
                PreviewOverlay(asset: asset)
                    .environmentObject(model)
                    .transition(.opacity)
                    .zIndex(10)
            }
        }
        .animation(.easeOut(duration: 0.18), value: model.previewAssetID != nil)
    }

    private var splitView: some View {
        NavigationSplitView(columnVisibility: $model.columnVisibility) {
            SidebarView()
                .navigationSplitViewColumnWidth(min: 208, ideal: 236, max: 300)
        } detail: {
            LibraryContentView()
                .inspector(isPresented: inspectorBinding) {
                    InspectorView()
                        .inspectorColumnWidth(min: 280, ideal: 320, max: 420)
                }
                .navigationTitle("STJ Media Viewer")
                .navigationSubtitle(model.breadcrumb)
        }
        .frame(minWidth: 1100, minHeight: 680)
        .task {
            // 验收截图辅助：启动参数直接打开设置窗口（默认不启用，需要在命令行显式传入）。
            if UserDefaults.standard.bool(forKey: "openSettingsOnLaunch") {
                try? await Task.sleep(nanoseconds: 700_000_000)
                openSettings()
                AppLog.breadcrumb("启动参数打开设置窗口")
            }
        }
        .alert("出错了", isPresented: Binding(
            get: { model.presentedError != nil },
            set: { if !$0 { model.presentedError = nil } }
        )) {
            Button("好") { model.presentedError = nil }
                .keyboardShortcut(.defaultAction)
        } message: {
            Text(model.presentedError ?? "")
        }
        .sheet(isPresented: $model.isBatchEditorPresented) {
            BatchEditView()
                .environmentObject(model)
        }
        .sheet(isPresented: Binding(
            get: { model.galleryAssetID != nil },
            set: { if !$0 { model.closeGallery() } }
        )) {
            GalleryView()
                .environmentObject(model)
        }
        .sheet(isPresented: Binding(
            get: { !settings.hasCompletedOnboarding },
            set: { presented in if !presented { settings.hasCompletedOnboarding = true } }
        )) {
            OnboardingView().environmentObject(model).environmentObject(settings)
                .presentationBackground(.clear)
        }
        .sheet(isPresented: $model.isCloudAlbumPresented) {
            CloudAlbumView(library: model, settings: settings)
        }
        .sheet(isPresented: $model.isDuplicateSheetPresented) {
            DuplicatesView()
                .environmentObject(model)
        }
        .sheet(isPresented: $model.showsAIQueue) {
            AIQueueView()
                .environmentObject(model)
        }
        .sheet(isPresented: $model.showsCardImport) {
            CardImportSheet()
                .environmentObject(model)
        }
        .sheet(isPresented: $model.showsLocalSend) {
            LocalSendSheet(service: localSend, settings: settings)
                .environmentObject(model)
        }
        .alert("删除临时素材库？", isPresented: Binding(
            get: { model.pendingTemporaryDeletion != nil },
            set: { presented in if !presented { model.pendingTemporaryDeletion = nil } }
        )) {
            Button("删除", role: .destructive) {
                if let tab = model.pendingTemporaryDeletion {
                    model.deleteTemporaryLibrary(tab)
                }
                model.pendingTemporaryDeletion = nil
            }
            Button("取消", role: .cancel) { model.pendingTemporaryDeletion = nil }
        } message: {
            Text("会删除临时素材库里的副本文件，不会影响原始存储卡或文件夹。")
        }
        .onDrop(of: [.fileURL], isTargeted: nil) { providers in
            handleFolderDrop(providers)
        }
    }

    /// 把文件夹拖进窗口：复制到临时目录并建立临时素材库标签页。
    private func handleFolderDrop(_ providers: [NSItemProvider]) -> Bool {
        guard let provider = providers.first(where: {
            $0.hasItemConformingToTypeIdentifier(UTType.fileURL.identifier)
        }) else { return false }
        provider.loadItem(forTypeIdentifier: UTType.fileURL.identifier, options: nil) { item, _ in
            var url: URL?
            if let data = item as? Data {
                url = URL(dataRepresentation: data, relativeTo: nil)
            } else if let value = item as? URL {
                url = value
            }
            guard let url else { return }
            Task { @MainActor in
                var isDirectory: ObjCBool = false
                guard FileManager.default.fileExists(atPath: url.path, isDirectory: &isDirectory),
                      isDirectory.boolValue else {
                    model.showStatus("请拖入文件夹（包含素材的目录）")
                    return
                }
                await model.createTemporaryLibrary(from: url)
            }
        }
        return true
    }
}