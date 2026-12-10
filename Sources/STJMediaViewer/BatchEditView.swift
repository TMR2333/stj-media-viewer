import STJCore
import SwiftUI

/// 批量填写：把勾选的字段一次性写入所选素材（对齐 Windows 版的“批量填写”）。
/// 字段按用途分组折叠；只有勾选的字段进入补丁，未勾选保持原值。
struct BatchEditView: View {
    @EnvironmentObject private var model: LibraryModel

    // 基本
    @State private var ratingEnabled = false
    @State private var rating = 0
    @State private var colorEnabled = false
    @State private var colorLabel: String = ""
    @State private var pickEnabled = false
    @State private var pick: Int? = 1
    @State private var postEnabled = false
    @State private var postProcess = 2

    // 主题与地点
    @State private var placeEnabled = false
    @State private var country = ""
    @State private var province = ""
    @State private var city = ""
    @State private var themesEnabled = false
    @State private var themes = ""
    @State private var toneEnabled = false
    @State private var tone = ""
    @State private var logEnabled = false
    @State private var isLog = true

    // 拍摄信息
    @State private var capturedEnabled = false
    @State private var capturedDate = Date()
    @State private var cameraMakeEnabled = false
    @State private var cameraMake = ""
    @State private var deviceEnabled = false
    @State private var deviceKey = ""
    @State private var titleEnabled = false
    @State private var title = ""

    // 关键词
    @State private var keywordsEnabled = false
    @State private var keywordsMode = 0 // 0 追加、1 替换
    @State private var keywords = ""

    // 自定义维度
    @State private var customEnabled = false
    @State private var customDimension = ""
    @State private var customValue = ""

    // 位置
    @State private var coordinateEnabled = false
    @State private var latitudeText = ""
    @State private var longitudeText = ""

    // 折叠状态：默认展开基本，其它折叠。
    @State private var expandedGroups: Set<String> = ["basic"]

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack {
                Text("批量填写").font(.headline)
                Spacer()
                Text("已选择 \(model.selection.count) 项")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
            }
            .padding(.horizontal, 16)
            .padding(.top, 16)
            .padding(.bottom, 10)
            Divider()

            ScrollView {
                VStack(alignment: .leading, spacing: 6) {
                    group("basic", title: "基本") {
                        row(enabled: $ratingEnabled, title: "评分") {
                            StarRatingControl(rating: rating) { rating = $0 }
                        }
                        row(enabled: $colorEnabled, title: "色标") {
                            Picker("色标", selection: $colorLabel) {
                                Text("无").tag("")
                                ForEach(ColorLabelOption.allCases) { option in
                                    Text(option.title).tag(option.rawValue)
                                }
                            }
                            .labelsHidden()
                            .frame(width: 120)
                            .controlSize(.small)
                        }
                        row(enabled: $pickEnabled, title: "选用") {
                            Picker("选用", selection: $pick) {
                                Text("未标记").tag(Int?.none)
                                Text("精选").tag(Int?.some(1))
                                Text("废片").tag(Int?.some(0))
                            }
                            .pickerStyle(.segmented)
                            .labelsHidden()
                            .frame(width: 180)
                            .controlSize(.small)
                        }
                        row(enabled: $postEnabled, title: "调色状态") {
                            Picker("调色状态", selection: $postProcess) {
                                Text("未调色").tag(1)
                                Text("已调色").tag(2)
                            }
                            .pickerStyle(.segmented)
                            .labelsHidden()
                            .frame(width: 160)
                            .controlSize(.small)
                        }
                    }

                    group("place", title: "地点与主题") {
                        row(enabled: $placeEnabled, title: "地点") {
                            HStack(spacing: 6) {
                                TextField("国家", text: $country)
                                    .frame(width: 72)
                                TextField("省份", text: $province)
                                    .frame(width: 72)
                                TextField("城市", text: $city)
                                    .frame(width: 72)
                            }
                            .textFieldStyle(.roundedBorder)
                            .help("留空的字段会清空；三项都填会组成「国家_省份_城市」")
                        }
                        row(enabled: $themesEnabled, title: "主题") {
                            TextField("用逗号分隔，第一个为主主题", text: $themes)
                                .textFieldStyle(.roundedBorder)
                                .frame(width: 220)
                        }
                        row(enabled: $toneEnabled, title: "影调") {
                            TextField("例如：冷调", text: $tone)
                                .textFieldStyle(.roundedBorder)
                                .frame(width: 180)
                        }
                        row(enabled: $logEnabled, title: "Log") {
                            Toggle("标记为 Log 素材", isOn: $isLog)
                                .toggleStyle(.switch)
                                .controlSize(.mini)
                        }
                    }

                    group("shot", title: "拍摄信息") {
                        row(enabled: $capturedEnabled, title: "拍摄时间") {
                            DatePicker("拍摄时间", selection: $capturedDate,
                                       displayedComponents: [.date, .hourAndMinute])
                                .labelsHidden()
                                .datePickerStyle(.compact)
                                .controlSize(.small)
                                .frame(width: 190)
                        }
                        row(enabled: $cameraMakeEnabled, title: "相机品牌") {
                            TextField("例如：Canon", text: $cameraMake)
                                .textFieldStyle(.roundedBorder)
                                .frame(width: 180)
                        }
                        row(enabled: $deviceEnabled, title: "设备标识") {
                            TextField("例如：iPhone 16 Pro", text: $deviceKey)
                                .textFieldStyle(.roundedBorder)
                                .frame(width: 200)
                        }
                        row(enabled: $titleEnabled, title: "标题") {
                            TextField("素材标题", text: $title)
                                .textFieldStyle(.roundedBorder)
                                .frame(width: 240)
                        }
                    }

                    group("keywords", title: "关键词") {
                        row(enabled: $keywordsEnabled, title: "关键词") {
                            HStack(spacing: 6) {
                                Picker("模式", selection: $keywordsMode) {
                                    Text("追加").tag(0)
                                    Text("替换").tag(1)
                                }
                                .pickerStyle(.segmented)
                                .labelsHidden()
                                .frame(width: 96)
                                .controlSize(.small)
                                TextField("用逗号分隔", text: $keywords)
                                    .textFieldStyle(.roundedBorder)
                                    .frame(width: 180)
                            }
                        }
                        Text("追加：保留已有关键词，只补新词；替换：整组覆盖。")
                            .font(.system(size: 10))
                            .foregroundStyle(.tertiary)
                            .padding(.leading, 28)
                    }

                    group("custom", title: "自定义维度") {
                        row(enabled: $customEnabled, title: "维度") {
                            HStack(spacing: 6) {
                                TextField("维度名", text: $customDimension)
                                    .textFieldStyle(.roundedBorder)
                                    .frame(width: 110)
                                TextField("值（留空=删除该维度）", text: $customValue)
                                    .textFieldStyle(.roundedBorder)
                                    .frame(width: 180)
                            }
                        }
                    }

                    group("coordinate", title: "位置坐标") {
                        row(enabled: $coordinateEnabled, title: "经纬度") {
                            HStack(spacing: 6) {
                                TextField("纬度 -90…90", text: $latitudeText)
                                    .textFieldStyle(.roundedBorder)
                                    .frame(width: 110)
                                    .overlay(alignment: .trailing) {
                                        if CoordinateInput.parseLatitude(latitudeText).isInvalid {
                                            Image(systemName: "exclamationmark.triangle.fill")
                                                .font(.system(size: 9))
                                                .foregroundStyle(.orange)
                                                .padding(.trailing, 4)
                                        }
                                    }
                                TextField("经度 -180…180", text: $longitudeText)
                                    .textFieldStyle(.roundedBorder)
                                    .frame(width: 118)
                                    .overlay(alignment: .trailing) {
                                        if CoordinateInput.parseLongitude(longitudeText).isInvalid {
                                            Image(systemName: "exclamationmark.triangle.fill")
                                                .font(.system(size: 9))
                                                .foregroundStyle(.orange)
                                                .padding(.trailing, 4)
                                        }
                                    }
                            }
                        }
                        Text("留空表示不改；经纬度需同时有效才会写入（修约到 6 位小数）。")
                            .font(.system(size: 10))
                            .foregroundStyle(.tertiary)
                            .padding(.leading, 28)
                    }
                }
                .padding(16)
            }
            .frame(maxHeight: 420)

            Divider()
            HStack(spacing: 8) {
                Text("只写入勾选的字段，未勾选的字段保持原值。")
                    .font(.system(size: 10))
                    .foregroundStyle(.tertiary)
                Spacer()
                Button("取消") { model.isBatchEditorPresented = false }
                    .keyboardShortcut(.cancelAction)
                Button("应用到 \(model.selection.count) 项") { apply() }
                    .buttonStyle(.borderedProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(model.selection.isEmpty)
            }
            .padding(14)
        }
        .frame(width: 580)
    }

    private func group<Content: View>(_ id: String, title: String,
                                      @ViewBuilder content: () -> Content) -> some View {
        let content = content()
        return DisclosureGroup(isExpanded: Binding(
            get: { expandedGroups.contains(id) },
            set: { isOpen in
                if isOpen { expandedGroups.insert(id) } else { expandedGroups.remove(id) }
            }
        )) {
            VStack(alignment: .leading, spacing: 10) {
                content
            }
            .padding(.top, 8)
            .padding(.leading, 4)
        } label: {
            Text(title)
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(.secondary)
        }
        .padding(.vertical, 2)
    }

    private func row<Content: View>(enabled: Binding<Bool>, title: String,
                                    @ViewBuilder content: () -> Content) -> some View {
        HStack(spacing: 10) {
            Toggle("", isOn: enabled)
                .toggleStyle(.checkbox)
                .labelsHidden()
                .frame(width: 18)
            Text(title)
                .font(.system(size: 11))
                .foregroundStyle(enabled.wrappedValue ? .primary : .secondary)
                .frame(width: 70, alignment: .leading)
            content()
                .disabled(!enabled.wrappedValue)
                .opacity(enabled.wrappedValue ? 1 : 0.45)
            Spacer(minLength: 0)
        }
    }

    /// 把逗号/分号分隔的文本拆成关键词数组。
    private func splitKeywords(_ text: String) -> [String] {
        text
            .split(whereSeparator: { ",，;；".contains($0) })
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
    }

    private func apply() {
        var patch = AssetPatch()
        if ratingEnabled { patch.rating = rating }
        if colorEnabled { patch.colorLabel = colorLabel.isEmpty ? .clear : .set(colorLabel) }
        if pickEnabled { patch.isPick = pick.map { .set($0) } ?? .clear }
        if postEnabled { patch.postProcess = postProcess }

        if placeEnabled {
            patch.country = country.isEmpty ? .clear : .set(country)
            patch.province = province.isEmpty ? .clear : .set(province)
            patch.city = city.isEmpty ? .clear : .set(city)
        }
        if themesEnabled {
            let values = splitKeywords(themes)
            patch.themes = values.isEmpty ? .clear : .set(values)
        }
        if toneEnabled { patch.tone = tone.isEmpty ? .clear : .set(tone) }
        if logEnabled { patch.isLog = .set(isLog) }

        if capturedEnabled { patch.capturedAt = .set(capturedDate) }
        if cameraMakeEnabled { patch.cameraMake = cameraMake.isEmpty ? .clear : .set(cameraMake) }
        if deviceEnabled { patch.deviceKey = deviceKey.isEmpty ? .clear : .set(deviceKey) }
        if titleEnabled { patch.title = title.isEmpty ? .clear : .set(title) }

        if keywordsEnabled {
            let values = splitKeywords(keywords)
            if values.isEmpty {
                model.showStatus("关键词为空：追加模式无需填写，替换模式会清空关键词")
            }
            if keywordsMode == 0 {
                patch.keywordsAdd = values
            } else {
                patch.keywords = .set(values)
            }
        }

        if customEnabled {
            let dimension = customDimension.trimmingCharacters(in: .whitespaces)
            guard !dimension.isEmpty else {
                model.showStatus("自定义维度需要填写维度名")
                return
            }
            patch.customFields = .set([dimension: customValue])
        }

        if coordinateEnabled {
            let latitude = CoordinateInput.parseLatitude(latitudeText)
            let longitude = CoordinateInput.parseLongitude(longitudeText)
            if latitude.isInvalid || longitude.isInvalid {
                model.showStatus("经纬度超出范围或不是数字（纬度 -90…90，经度 -180…180）")
                return
            }
            switch (latitude.value, longitude.value) {
            case let (lat?, lon?):
                patch.latitude = .set(MapCoordinate.rounded(lat))
                patch.longitude = .set(MapCoordinate.rounded(lon))
            case (nil, nil):
                break
            default:
                model.showStatus("经纬度需要同时填写（或都不填）")
                return
            }
        }

        guard !patch.isEmpty else {
            model.showStatus("没有勾选要修改的字段")
            return
        }
        model.submitBatchEdit(patch)
    }
}