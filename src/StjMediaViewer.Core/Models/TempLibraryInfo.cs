namespace StjMediaViewer.Core.Models;

/// <summary>
/// 导卡时创建的临时素材库登记项。
/// 临时库本身仍是一个普通的 <see cref="LibraryRoot"/>（目录在 TempLibraries 下），
/// 这里额外记录它的展示名、创建时间和合并目标，用于标签页着色、关闭时询问与「导入到素材库」。
/// </summary>
public sealed class TempLibraryInfo
{
    /// <summary>库根 id（等同于 <see cref="LibraryRoot.Id"/>）。</summary>
    public string Id { get; set; } = "";

    /// <summary>标签页显示名（默认「临时库 09-14 18:20」）。</summary>
    public string Name { get; set; } = "";

    /// <summary>临时目录绝对路径。</summary>
    public string RootPath { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>合并目标目录（用户上次选的「导入到素材库」目标；为空表示还没选过）。</summary>
    public string MergeTargetRoot { get; set; } = "";

    /// <summary>导卡来源（设备名 + 卡号），只用于对话框说明。</summary>
    public string Source { get; set; } = "";
}
