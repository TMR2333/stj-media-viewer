using Microsoft.UI.Xaml;
using StjMediaViewer.App.Services;
using Microsoft.UI.Xaml.Controls;
using StjMediaViewer.App.ViewModels;

namespace StjMediaViewer.App.Views;

public sealed partial class OrganizePage : Page
{
    public OrganizeViewModel ViewModel { get; } = new();

    public OrganizePage()
    {
        InitializeComponent();
        Loaded += OnLoadedAsync;
        Loaded += (_, _) => PageLayout.Fit(PageScroll, PageContent);
    }

    private async void OnLoadedAsync(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.InitializeAsync();

            // 截图/验收用：STJ_DEMO_SPLIT_ORGANIZE=1 验证「排除部分素材并生成独立文件夹」
            if (Environment.GetEnvironmentVariable("STJ_DEMO_SPLIT_ORGANIZE") == "1")
            {
                await Task.Delay(1200);
                ViewModel.ExcludeFolderEnabled = true;
                var root = ViewModel.RootPath ?? "";
                if (!string.IsNullOrWhiteSpace(root))
                {
                    var firstSub = System.IO.Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                    ViewModel.ExcludedFolderPath = firstSub ?? root;
                }
                ViewModel.SelectedPrimaryIndex = ViewModel.DimensionChoices.IndexOf("拍摄年份");
                ViewModel.SelectedSecondaryIndex = ViewModel.SecondaryChoices.IndexOf("拍摄月份");
                await ViewModel.PreviewCommand.ExecuteAsync(null);
                Core.Util.Log.Info($"[split-organize] status={ViewModel.Status} | summary={ViewModel.Summary} | rows={ViewModel.PreviewRows.Count} | excluded={ViewModel.ExcludedFolderPath}");
                foreach (var row in ViewModel.PreviewRows.Take(4))
                    Core.Util.Log.Info($"[split-organize] target={row.Target}");
            }

            // 截图/验收用：STJ_DEMO_AI_ORGANIZE=1 直接按 AI 主题/影调生成计划
            if (Environment.GetEnvironmentVariable("STJ_DEMO_AI_ORGANIZE") == "1")
            {
                await Task.Delay(1200);
                await ViewModel.AiOrganizeCommand.ExecuteAsync(null);
                Core.Util.Log.Info($"[ai-organize] status={ViewModel.Status} | summary={ViewModel.Summary} | rows={ViewModel.PreviewRows.Count} | " +
                                   string.Join(" ; ", ViewModel.PreviewRows.Take(3).Select(r => r.Target)));
            }

            // 验收用：STJ_DEMO_XMP_REPAIR=1 直接跑「找回未转移的 XMP」并记录结果
            if (Environment.GetEnvironmentVariable("STJ_DEMO_XMP_REPAIR") == "1")
            {
                await ViewModel.RepairXmpCommand.ExecuteAsync(null);
                Core.Util.Log.Info($"[xmp-repair] status={ViewModel.Status} | summary={ViewModel.Summary} | warn={ViewModel.WarningText}");
            }
        }
        catch (Exception ex)
        {
            Core.Util.Log.Warn("整理页初始化失败", ex);
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
        else Frame.Navigate(typeof(LibraryPage));
    }

    private async void AiOrganize_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.AiOrganizeCommand.ExecuteAsync(null);
        if (!string.IsNullOrEmpty(ViewModel.WarningText)) AppEvents.SetError(ViewModel.WarningText);
    }

    private async void Preview_Click(object sender, RoutedEventArgs e) => await ViewModel.PreviewCommand.ExecuteAsync(null);

    private async void RepairXmp_Click(object sender, RoutedEventArgs e)
    {
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "找回未转移的 XMP？",
            Content = "会扫描所有媒体库目录里孤立的 .xmp（旁边已经没有主文件），按文件名匹配索引里的素材，" +
                      "复制到素材现在所在的文件夹。只复制、不删除原文件；目标已存在同名 XMP 时跳过。",
            PrimaryButtonText = "开始找回",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        await ViewModel.RepairXmpCommand.ExecuteAsync(null);
    }

    private async void PickExcludedFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
            };
            picker.FileTypeFilter.Add("*");
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                ViewModel.ExcludedFolderPath = folder.Path;
                Core.Util.Log.Info($"[organize] exclude folder = {folder.Path}");
            }
        }
        catch (Exception ex)
        {
            Core.Util.Log.Warn("选择排除文件夹失败", ex);
            AppEvents.SetError("选择文件夹失败：" + ex.Message);
        }
    }

    private async void Execute_Click(object sender, RoutedEventArgs e) => await ViewModel.ExecuteCommand.ExecuteAsync(null);

    private async void Undo_Click(object sender, RoutedEventArgs e) => await ViewModel.UndoCommand.ExecuteAsync(null);
}