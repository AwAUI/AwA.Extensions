// Port of src/views/statusBarManager.ts: live status bar for AwA Python & Pytest.
// - Active interpreter badge: "Python 3.x (.venv)" -> awacode.python.selectInterpreter
// - Doctor health badge: "Python Doctor ✓" / "Python Doctor ⚠" -> awacode.python.doctor

using AwA.Code.Extensibility;

namespace AwaPython;

public sealed record PythonStatusBarSnapshot(int AttachedCount, string InterpreterText, string DoctorText, string? InterpreterPath, string DoctorHealth);

public sealed class PythonStatusBarManager : IDisposable
{
    private readonly StatusBarItem? interpreterItem;
    private readonly StatusBarItem? doctorItem;

    private string interpreterText = "Python (未选择)";
    private string? interpreterPath;
    private string doctorText = "Python Doctor";
    /// <summary><c>healthy</c> | <c>degraded</c> | <c>missing-python</c> | <c>unknown</c>.</summary>
    private string doctorHealth = "unknown";

    public PythonStatusBarManager(StatusBarItem? interpreterItem, StatusBarItem? doctorItem)
    {
        this.interpreterItem = interpreterItem;
        this.doctorItem = doctorItem;
        if (interpreterItem is not null)
        {
            interpreterItem.Command = "awacode.python.selectInterpreter";
            interpreterItem.Tooltip = "当前 Python 解释器 — 点击切换 (Select Python Interpreter)";
        }
        if (doctorItem is not null)
        {
            doctorItem.Command = "awacode.python.doctor";
            doctorItem.Tooltip = "运行 Python 环境诊断 (Run Python Doctor)";
        }
        RenderAll();
    }

    public static PythonStatusBarManager Create(PythonHost host) => new(
        host.CreateStatusBarItem("python.interpreter", StatusBarAlignment.Left, 96),
        host.CreateStatusBarItem("python.doctor", StatusBarAlignment.Left, 95));

    public void UpdateFromWorkspace(PythonWorkspaceSnapshot? snapshot)
    {
        var active = snapshot?.ActiveInterpreter;
        if (active is not null)
        {
            interpreterText = active.DisplayLabel;
            interpreterPath = active.Path;
            if (interpreterItem is not null)
                interpreterItem.Tooltip = $"{active.DisplayLabel}\nPath: {active.Path}\nClick to switch interpreter";
        }
        else
        {
            interpreterText = "Python (未检测到)";
            interpreterPath = null;
        }
        RenderAll();
    }

    public void UpdateFromDoctor(PythonDoctorReport report)
    {
        doctorHealth = report.Health;
        doctorText = report.Health switch
        {
            "healthy" => "Python Doctor ✓",
            "degraded" => $"Python Doctor ⚠ {report.Recommendations.Count}",
            _ => "Python Doctor ⊗",
        };
        RenderAll();
    }

    private void RenderAll()
    {
        try
        {
            if (interpreterItem is not null)
            {
                interpreterItem.Text = interpreterText;
                interpreterItem.Show();
            }
            if (doctorItem is not null)
            {
                doctorItem.Text = doctorText;
                doctorItem.BackgroundColor = doctorHealth switch
                {
                    "missing-python" => "statusBarItem.errorBackground",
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

    public PythonStatusBarSnapshot GetSnapshot() => new(
        (interpreterItem is not null ? 1 : 0) + (doctorItem is not null ? 1 : 0),
        interpreterText,
        doctorText,
        interpreterPath,
        doctorHealth);

    public void Dispose()
    {
        foreach (var item in (ReadOnlySpan<StatusBarItem?>)[interpreterItem, doctorItem])
        {
            try { item?.Dispose(); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
        }
    }
}
