using System.Text.Json;
using System.Text.Json.Serialization;

namespace StjMediaViewer.Core.LocalSend;

/// <summary>LocalSend v2 设备信息（announce / register / info 通用）。</summary>
public sealed class LocalSendDeviceInfo
{
    public string Alias { get; set; } = "";
    public string Version { get; set; } = "2.0";
    public string DeviceModel { get; set; } = "Windows";
    public string DeviceType { get; set; } = "desktop";
    public string Fingerprint { get; set; } = "";
    public int Port { get; set; } = 53317;
    public string Protocol { get; set; } = "https";
    public bool Download { get; set; } = true;
    public bool Announce { get; set; } = true;
}

/// <summary>LocalSend prepare-upload 里的单个文件描述。</summary>
public sealed class LocalSendFileDto
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public string FileType { get; set; } = "application/octet-stream";
    public string? Sha256 { get; set; }
    public string? Preview { get; set; }
    public LocalSendFileMetadata? Metadata { get; set; }
}

public sealed class LocalSendFileMetadata
{
    public long? Modified { get; set; }
    public long? Accessed { get; set; }
}

public sealed class LocalSendPrepareUploadRequest
{
    public LocalSendDeviceInfo Info { get; set; } = new();
    public Dictionary<string, LocalSendFileDto> Files { get; set; } = new();
}

public sealed class LocalSendPrepareUploadResponse
{
    public string SessionId { get; set; } = "";
    public Dictionary<string, string> Files { get; set; } = new();
}

/// <summary>prepare-download 返回里的单个文件描述。</summary>
public sealed class LocalSendShareFileDto
{
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public string FileType { get; set; } = "application/octet-stream";
    public string? Sha256 { get; set; }
    public LocalSendFileMetadata? Metadata { get; set; }
}

public sealed class LocalSendPrepareDownloadResponse
{
    public LocalSendDeviceInfo Info { get; set; } = new();
    public string SessionId { get; set; } = "";
    public Dictionary<string, LocalSendShareFileDto> Files { get; set; } = new();
}

/// <summary>接收完成的单个文件。</summary>
public sealed class LocalSendIncomingFile
{
    public string FileId { get; set; } = "";
    public string OriginalName { get; set; } = "";
    public string TempPath { get; set; } = "";
    public string FinalPath { get; set; } = "";
    public string? Sha256 { get; set; }
    public long Size { get; set; }
    public string? Error { get; set; }
}

/// <summary>一次 LocalSend 会话（同一发送方、同一 prepare-upload）接收完成的批次。</summary>
public sealed class LocalSendIncomingBatch
{
    public string SessionId { get; set; } = "";
    public LocalSendDeviceInfo Sender { get; set; } = new();
    public string SenderIp { get; set; } = "";
    public List<LocalSendIncomingFile> Files { get; set; } = new();
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.Now;
}

/// <summary>分享清单里的一项（素材主文件或 XMP 边车）。</summary>
public sealed class LocalSendShareItem
{
    public string Path { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Category { get; set; }
}

public static class LocalSendJson
{
    public const string Version = "2.0";
    public const string MulticastAddress = "224.0.0.167";
    public const int DefaultPort = 53317;

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
