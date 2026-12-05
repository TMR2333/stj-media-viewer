using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StjMediaViewer.App.Views;
using System;
using System.Globalization;

namespace StjMediaViewer.App.Controls;

/// <summary>经纬度编辑器：可直接输入，也可打开地图选点窗口。</summary>
public sealed partial class LocationEditor : UserControl
{
    private bool _suppress;

    public LocationEditor()
    {
        InitializeComponent();
    }

    /// <summary>值变化（来自输入或地图选点）。</summary>
    public event EventHandler? LocationChanged;

    public double? Latitude
    {
        get => Parse(LatBox.Text);
        set { _suppress = true; LatBox.Text = value is { } v ? v.ToString("0.######", CultureInfo.InvariantCulture) : ""; _suppress = false; }
    }

    public double? Longitude
    {
        get => Parse(LonBox.Text);
        set { _suppress = true; LonBox.Text = value is { } v ? v.ToString("0.######", CultureInfo.InvariantCulture) : ""; _suppress = false; }
    }

    public void SetLocation(double? lat, double? lon)
    {
        _suppress = true;
        Latitude = lat;
        Longitude = lon;
        _suppress = false;
    }

    private static double? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private void Box_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppress) return;
        LocationChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void PickButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var result = await LocationPickerWindow.PickAsync(Latitude, Longitude);
            if (result is not { } point) return;
            SetLocation(point.Lat, point.Lon);
            LocationChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Core.Util.Log.Warn("地图选点失败", ex);
        }
    }
}
