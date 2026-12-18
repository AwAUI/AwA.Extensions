// Live Status Bar Manager for AwA TypeScript & JavaScript (port of src/views/statusBarManager.ts):
// - Runtime/PM badge: "TS <version> (<pm>)" -> awacode.typescript.selectPackageManager
// - Doctor badge: "TS Doctor ✓" / "TS Doctor ⚠" -> awacode.typescript.doctor

using System.Text.Json.Nodes;

namespace AwaTypeScript;

/// <summary><c>DoctorHealth</c> is a doctor health value or <c>unknown</c>.</summary>
public sealed record TsStatusBarSnapshot(
    int AttachedCount,
    string RuntimeText,
    string DoctorText,
    string? TypescriptVersion,
    string PackageManager,
    string DoctorHealth)
{
    public JsonObject ToJson() => new()
    {
        ["attachedCount"] = AttachedCount,
        ["runtimeText"] = RuntimeText,
        ["doctorText"] = DoctorText,
        ["typescriptVersion"] = TypescriptVersion,
        ["packageManager"] = PackageManager,
        ["doctorHealth"] = DoctorHealth,
    };
}

public sealed class TypeScriptStatusBarManager : IDisposable
{
    public const string RuntimeItemId = "runtime";
    public const string DoctorItemId = "doctor";

    private readonly IStatusItem? runtimeItem;
    private readonly IStatusItem? doctorItem;

    private string? typescriptVersion;
    private string packageManager = "npm";
    private string runtimeText = "TS · npm";
    private string doctorText = "TS Doctor";
    private string doctorHealth = "unknown";

    public TypeScriptStatusBarManager(ITypeScriptHost host)
    {
        runtimeItem = host.CreateStatusBarItem(RuntimeItemId, 98);
        if (runtimeItem is not null)
        {
            runtimeItem.Command = "awacode.typescript.selectPackageManager";
            runtimeItem.Tooltip = "TypeScript 版本与包管理器 — 点击切换 (Select Package Manager)";
        }

        doctorItem = host.CreateStatusBarItem(DoctorItemId, 97);
        if (doctorItem is not null)
        {
            doctorItem.Command = "awacode.typescript.doctor";
            doctorItem.Tooltip = "运行 TypeScript & Node 环境诊断 (Run TypeScript Doctor)";
        }

        RenderAll();
    }

    public void UpdateFromWorkspace(TsWorkspaceSnapshot? snapshot)
    {
        typescriptVersion = snapshot?.TypescriptVersion;
        packageManager = snapshot?.PackageManager.PackageManager ?? "npm";
        runtimeText = !string.IsNullOrEmpty(typescriptVersion)
            ? $"TS {typescriptVersion} ({packageManager})"
            : $"TS ({packageManager})";
        RenderAll();
    }

    public void UpdateFromDoctor(TypeScriptDoctorReport report)
    {
        doctorHealth = report.Health;
        if (!string.IsNullOrEmpty(report.Workspace.TypescriptVersion) && string.IsNullOrEmpty(typescriptVersion))
        {
            typescriptVersion = report.Workspace.TypescriptVersion;
            runtimeText = $"TS {typescriptVersion} ({packageManager})";
        }
        doctorText = report.Health switch
        {
            "healthy" => "TS Doctor ✓",
            "degraded" => $"TS Doctor ⚠ {report.Recommendations.Count}",
            _ => "TS Doctor ⊗",
        };
        RenderAll();
    }

    /// <summary>Theme color for the doctor item background (null = default).</summary>
    internal string? DoctorBackgroundColor => doctorHealth switch
    {
        "missing-runtime" => "statusBarItem.errorBackground",
        "degraded" => "statusBarItem.warningBackground",
        _ => null,
    };

    private void RenderAll()
    {
        try
        {
            if (runtimeItem is not null)
            {
                runtimeItem.Text = runtimeText;
                runtimeItem.Show();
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
            // Ignore optional status bar transport failures.
        }
    }

    public TsStatusBarSnapshot GetSnapshot() => new(
        (runtimeItem is not null ? 1 : 0) + (doctorItem is not null ? 1 : 0),
        runtimeText,
        doctorText,
        typescriptVersion,
        packageManager,
        doctorHealth);

    public void Dispose()
    {
        foreach (var item in new[] { runtimeItem, doctorItem })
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
