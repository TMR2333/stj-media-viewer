using Microsoft.UI.Xaml.Controls;

namespace StjMediaViewer.App.Views;

/// <summary>「显示」菜单里的文件视图切换：网格 / 画廊 / 时间线 / 地图。</summary>
public static class MediaViewMenu
{
    public static void Navigate(Frame frame, string tag)
    {
        switch (tag)
        {
            case "grid":
                frame.Navigate(typeof(LibraryPage));
                break;
            case "gallery":
                frame.Navigate(typeof(GalleryPage));
                break;
            case "timeline":
                frame.Navigate(typeof(TimelinePage));
                break;
            case "map":
                frame.Navigate(typeof(MapPage));
                break;
        }
    }
}
