using System.Text.Json.Nodes;

namespace AwaGo;

public sealed record GoStatusBarSnapshot(int AttachedCount, string ModuleText, string DoctorText, string Health)
{
    public JsonObject ToJson() => new()
    {
        ["attachedCount"] = AttachedCount,
        ["moduleText"] = ModuleText,
        ["doctorText"] = DoctorText,
        ["health"] = Health,
    };
}

/// <summary>
/// Port of <c>GoStatusBarManager</c> (extension.ts): "Go &lt;version&gt; (&lt;module&gt;)" and "Go Doctor" status bar items.
/// Items are optional: on hosts without a status bar the manager keeps its texts but renders nothing.
/// </summary>
public sealed class GoStatusBarManager : IDisposable
{
    private readonly IGoStatusBarItem? moduleItem;
    private readonly IGoStatusBarItem? doctorItem;
    private string moduleText = "Go";
    private string doctorText = "Go Doctor";
    private string health = "unknown";

    public GoStatusBarManager(GoHost host)
    {
        moduleItem = host.SafeCreateStatusBarItem("module", 98);
        if (moduleItem is not null)
        {
            moduleItem.Command = "awacode.go.inspectModule";
            moduleItem.Tooltip = "查看 Go 模块与 go.mod 信息 (Inspect Go Module)";
        }

        doctorItem = host.SafeCreateStatusBarItem("doctor", 97);
        if (doctorItem is not null)
        {
            doctorItem.Command = "awacode.go.doctor";
            doctorItem.Tooltip = "运行 Go Doctor 工具链诊断 (Run Go Doctor)";
        }

        Render();
    }

    public void UpdateFromWorkspace(GoWorkspaceSnapshot? snapshot)
    {
        var mod = snapshot?.PrimaryModule;
        if (!string.IsNullOrEmpty(mod?.ModulePath))
        {
            string modulePath = mod.ModulePath;
            string shortName = modulePath[(modulePath.LastIndexOf('/') + 1)..];
            moduleText = string.IsNullOrEmpty(mod.GoVersion) ? $"Go ({shortName})" : $"Go {mod.GoVersion} ({shortName})";
        }
        else
        {
            moduleText = "Go";
        }
        Render();
    }

    public void UpdateFromDoctor(GoDoctorReport report)
    {
        health = report.Health;
        doctorText = report.Health switch
        {
            "healthy" => "Go Doctor ✓",
            "degraded" => $"Go Doctor ⚠ {report.Recommendations.Count}",
            _ => "Go Doctor ⊗",
        };
        Render();
    }

    private void Render()
    {
        try
        {
            if (moduleItem is not null)
            {
                moduleItem.Text = moduleText;
                moduleItem.Show();
            }
            if (doctorItem is not null)
            {
                doctorItem.Text = doctorText;
                doctorItem.BackgroundColor = health switch
                {
                    "missing-go" => "statusBarItem.errorBackground",
                    "degraded" => "statusBarItem.warningBackground",
                    _ => null,
                };
                doctorItem.Show();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Guard optional status bar transport failures.
        }
    }

    public GoStatusBarSnapshot GetSnapshot() =>
        new((moduleItem is null ? 0 : 1) + (doctorItem is null ? 0 : 1), moduleText, doctorText, health);

    public void Dispose()
    {
        foreach (var item in (ReadOnlySpan<IGoStatusBarItem?>)[moduleItem, doctorItem])
        {
            try { item?.Dispose(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
    }
}
