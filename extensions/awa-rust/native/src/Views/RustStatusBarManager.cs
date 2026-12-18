// Port of RustStatusBarManager (src/extension.ts):
// 1. "Rust 2021 (crate)" / "Rust Workspace (n)" -> awacode.rust.inspectCrate
// 2. "Rust Doctor" / "Rust Doctor ✓" / "Rust Doctor ⚠ n" / "Rust Doctor ⊗" -> awacode.rust.doctor

using System.Text.Json.Nodes;

namespace AwaRust;

public sealed record RustStatusBarSnapshot(int AttachedCount, string CrateText, string DoctorText, string Health)
{
    public JsonObject ToJson() => new()
    {
        ["attachedCount"] = AttachedCount,
        ["crateText"] = CrateText,
        ["doctorText"] = DoctorText,
        ["health"] = Health,
    };
}

public sealed class RustStatusBarManager : IDisposable
{
    public const string CrateItemId = "crate";
    public const string DoctorItemId = "doctor";

    private readonly IStatusBarItemView? crateItem;
    private readonly IStatusBarItemView? doctorItem;
    private string crateText = "Rust";
    private string doctorText = "Rust Doctor";
    private string health = "unknown";

    public RustStatusBarManager(IRustHost host)
    {
        crateItem = host.CreateStatusBarItem(CrateItemId, 98);
        if (crateItem is not null)
        {
            crateItem.Command = "awacode.rust.inspectCrate";
            crateItem.Tooltip = "查看 Cargo.toml Crate 与工作区信息 (Inspect Crate)";
        }

        doctorItem = host.CreateStatusBarItem(DoctorItemId, 97);
        if (doctorItem is not null)
        {
            doctorItem.Command = "awacode.rust.doctor";
            doctorItem.Tooltip = "运行 Rust Doctor 工具链诊断 (Run Rust Doctor)";
        }

        Render();
    }

    public void UpdateFromWorkspace(CargoWorkspaceSnapshot? snapshot)
    {
        var pkg = snapshot?.PrimaryCrate?.Package;
        string? wsEdition = snapshot?.WorkspaceManifest?.Workspace?.PackageEdition;
        if (pkg?.Name is { Length: > 0 } name)
        {
            string? ed = pkg.Edition ?? wsEdition;
            crateText = ed is { Length: > 0 } ? $"Rust {ed} ({name})" : $"Rust ({name})";
        }
        else if (snapshot?.WorkspaceManifest?.Workspace is { } ws)
        {
            crateText = $"Rust Workspace ({ws.Members.Count})";
        }
        else
        {
            crateText = "Rust";
        }
        Render();
    }

    public void UpdateFromDoctor(RustDoctorReport report)
    {
        health = report.Health;
        doctorText = report.Health switch
        {
            "healthy" => "Rust Doctor ✓",
            "degraded" => $"Rust Doctor ⚠ {report.Recommendations.Count}",
            _ => "Rust Doctor ⊗",
        };
        Render();
    }

    private void Render()
    {
        try
        {
            if (crateItem is not null)
            {
                crateItem.Text = crateText;
                crateItem.Show();
            }
            if (doctorItem is not null)
            {
                doctorItem.Text = doctorText;
                doctorItem.BackgroundColor = health switch
                {
                    "missing-rustc" => "statusBarItem.errorBackground",
                    "degraded" => "statusBarItem.warningBackground",
                    _ => null,
                };
                doctorItem.Show();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or IOException)
        {
            // Guard optional status bar transport failures.
        }
    }

    public RustStatusBarSnapshot GetSnapshot() =>
        new((crateItem is null ? 0 : 1) + (doctorItem is null ? 0 : 1), crateText, doctorText, health);

    public void Dispose()
    {
        foreach (var item in (ReadOnlySpan<IStatusBarItemView?>)[crateItem, doctorItem])
        {
            try { item?.Dispose(); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
        }
    }
}
