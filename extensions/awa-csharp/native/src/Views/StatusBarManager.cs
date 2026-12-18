// Live Status Bar Three-Piece Suite (matching C# Dev Kit UX 1:1):
// 1. "Debug Any CPU" (buildConfiguration + optional TFM) -> awacode.csharp.selectConfiguration
// 2. "解决方案: <fileName> (项目: <count>)" -> awacode.csharp.selectSolution
// 3. "C# Doctor" (or "C# Doctor ⊗ <errors> ⚠ <warnings>") -> awacode.csharp.doctor
// Port of src/views/statusBarManager.ts.

using System.Text.Json.Nodes;
using AwA.Code.Extensibility;

namespace AwaCSharp;

/// <summary>Port of the TS <c>StatusBarStateSnapshot</c>; <c>DoctorHealth</c> is a doctor health value or <c>unknown</c>.</summary>
public sealed record StatusBarStateSnapshot(
    int AttachedCount,
    string ConfigurationText,
    string SolutionText,
    string DoctorText,
    int ErrorCount,
    int WarningCount,
    string DoctorHealth)
{
    public JsonObject ToJson() => new()
    {
        ["attachedCount"] = AttachedCount,
        ["configurationText"] = ConfigurationText,
        ["solutionText"] = SolutionText,
        ["doctorText"] = DoctorText,
        ["errorCount"] = ErrorCount,
        ["warningCount"] = WarningCount,
        ["doctorHealth"] = DoctorHealth,
    };
}

public sealed class CSharpStatusBarManager : IDisposable
{
    public const string ConfigurationItemId = "configuration";
    public const string SolutionItemId = "solution";
    public const string DoctorItemId = "doctor";

    private readonly Func<ExtensionSettings> getSettings;
    private readonly StatusBarItem? configItem;
    private readonly StatusBarItem? solutionItem;
    private readonly StatusBarItem? doctorItem;

    private string configurationText = "Debug Any CPU";
    private string solutionText = "解决方案: 无 (项目: 0)";
    private string doctorText = "C# Doctor";
    private int errorCount;
    private int warningCount;
    private string doctorHealth = "unknown";

    public CSharpStatusBarManager(CSharpHost host)
        : this(host.GetSettings, (id, priority) => host.CreateStatusBarItem(id, StatusBarAlignment.Left, priority))
    {
    }

    /// <summary>Host-independent constructor (tests pass a factory returning null: no attached items).</summary>
    internal CSharpStatusBarManager(Func<ExtensionSettings> getSettings, Func<string, double, StatusBarItem?> createItem)
    {
        this.getSettings = getSettings;

        configItem = createItem(ConfigurationItemId, 102);
        if (configItem is not null)
        {
            configItem.Command = "awacode.csharp.selectConfiguration";
            configItem.Tooltip = "切换 .NET 构建配置与目标框架 (Select Build Configuration / TFM)";
        }

        solutionItem = createItem(SolutionItemId, 101);
        if (solutionItem is not null)
        {
            solutionItem.Command = "awacode.csharp.selectSolution";
            solutionItem.Tooltip = "切换活动解决方案 (Select Active Solution)";
        }

        doctorItem = createItem(DoctorItemId, 100);
        if (doctorItem is not null)
        {
            doctorItem.Command = "awacode.csharp.doctor";
            doctorItem.Tooltip = "运行 C# & .NET 环境诊断 (Run C# Doctor)";
        }

        RenderAll();
    }

    public void UpdateFromWorkspace(WorkspaceModelSnapshot? snapshot)
    {
        string cfg = snapshot?.SelectedConfiguration ?? getSettings().BuildConfiguration;
        string tfm = snapshot?.SelectedTargetFramework ?? getSettings().TargetFramework;
        configurationText = !string.IsNullOrEmpty(tfm) ? $"{cfg} Any CPU ({tfm})" : $"{cfg} Any CPU";

        if (snapshot?.ActiveSolution is { } active)
        {
            string fileName = SolutionNodeCompat.Basename(active.FilePath);
            int projCount = active.Projects.Count;
            solutionText = $"解决方案: {fileName} (项目: {projCount})";
        }
        else
        {
            int projCount = snapshot?.Projects.Count ?? 0;
            solutionText = $"解决方案: 无 (项目: {projCount})";
        }

        RenderAll();
    }

    public void UpdateDiagnostics(int errors, int warnings)
    {
        errorCount = Math.Max(0, errors);
        warningCount = Math.Max(0, warnings);
        RebuildDoctorText();
        RenderAll();
    }

    public void UpdateFromDoctor(CSharpDoctorReport report)
    {
        doctorHealth = report.Health;
        if (report.Health == "missing-sdk" && errorCount == 0)
        {
            errorCount = 1;
        }
        else if (report.Health == "degraded" && warningCount == 0)
        {
            warningCount = Math.Max(1, report.Recommendations.Count);
        }
        else if (report.Health == "healthy" && report.Recommendations.Count == 0)
        {
            errorCount = 0;
            warningCount = 0;
        }
        RebuildDoctorText();
        RenderAll();
    }

    private void RebuildDoctorText()
    {
        if (errorCount > 0 || warningCount > 0)
            doctorText = $"C# Doctor ⊗ {errorCount} ⚠ {warningCount}";
        else if (doctorHealth == "healthy")
            doctorText = "C# Doctor ✓";
        else
            doctorText = "C# Doctor";
    }

    /// <summary>Theme color for the doctor item background (null = default).</summary>
    internal string? DoctorBackgroundColor =>
        errorCount > 0
            ? "statusBarItem.errorBackground"
            : (warningCount > 0 || doctorHealth == "degraded" ? "statusBarItem.warningBackground" : null);

    private void RenderAll()
    {
        try
        {
            if (configItem is not null)
            {
                configItem.Text = configurationText;
                configItem.Show();
            }
            if (solutionItem is not null)
            {
                solutionItem.Text = solutionText;
                solutionItem.Show();
            }
            if (doctorItem is not null)
            {
                doctorItem.Text = doctorText;
                doctorItem.BackgroundColor = DoctorBackgroundColor;
                doctorItem.Show();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or IOException)
        {
            // Guard optional status bar transport errors cleanly.
        }
    }

    public StatusBarStateSnapshot GetSnapshot()
    {
        int attachedCount = (configItem is not null ? 1 : 0) + (solutionItem is not null ? 1 : 0) + (doctorItem is not null ? 1 : 0);
        return new StatusBarStateSnapshot(
            attachedCount,
            configurationText,
            solutionText,
            doctorText,
            errorCount,
            warningCount,
            doctorHealth);
    }

    public void Dispose()
    {
        foreach (var item in new[] { configItem, solutionItem, doctorItem })
        {
            try
            {
                item?.Dispose();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or IOException)
            {
                // Ignore.
            }
        }
    }
}
