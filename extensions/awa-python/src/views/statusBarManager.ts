// Live Status Bar Manager for AwA Python & Pytest:
// - Active interpreter badge: "Python 3.x (.venv)" -> awacode.python.selectInterpreter
// - Doctor health badge: "Python Doctor ✓" / "Python Doctor ⚠" -> awacode.python.doctor

import type { PythonWorkspaceSnapshot } from '../env/pythonEnvironmentDetector.ts';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { StatusBarItem } from '../host/vscodeTypes.ts';
import type { PythonDoctorReport } from '../server/pythonToolingDetector.ts';

export interface PythonStatusBarSnapshot {
	attachedCount: number;
	interpreterText: string;
	doctorText: string;
	interpreterPath: string | null;
	doctorHealth: PythonDoctorReport['health'] | 'unknown';
}

export class PythonStatusBarManager {
	private readonly runtime: HostRuntime;
	private readonly interpreterItem: StatusBarItem | undefined;
	private readonly doctorItem: StatusBarItem | undefined;

	private interpreterText = 'Python (未选择)';
	private interpreterPath: string | null = null;
	private doctorText = 'Python Doctor';
	private doctorHealth: PythonDoctorReport['health'] | 'unknown' = 'unknown';

	constructor(runtime: HostRuntime) {
		this.runtime = runtime;
		const left = runtime.vscode.StatusBarAlignment?.Left ?? 1;

		this.interpreterItem = runtime.safeCreateStatusBarItem(left, 96);
		if (this.interpreterItem) {
			this.interpreterItem.command = 'awacode.python.selectInterpreter';
			this.interpreterItem.tooltip = '当前 Python 解释器 — 点击切换 (Select Python Interpreter)';
		}

		this.doctorItem = runtime.safeCreateStatusBarItem(left, 95);
		if (this.doctorItem) {
			this.doctorItem.command = 'awacode.python.doctor';
			this.doctorItem.tooltip = '运行 Python 环境诊断 (Run Python Doctor)';
		}

		this.renderAll();
	}

	public updateFromWorkspace(snapshot: PythonWorkspaceSnapshot | null): void {
		const active = snapshot?.activeInterpreter ?? null;
		if (active) {
			this.interpreterText = active.displayLabel;
			this.interpreterPath = active.path;
			if (this.interpreterItem) {
				this.interpreterItem.tooltip = `${active.displayLabel}\nPath: ${active.path}\nClick to switch interpreter`;
			}
		} else {
			this.interpreterText = 'Python (未检测到)';
			this.interpreterPath = null;
		}
		this.renderAll();
	}

	public updateFromDoctor(report: PythonDoctorReport): void {
		this.doctorHealth = report.health;
		if (report.health === 'healthy') {
			this.doctorText = 'Python Doctor ✓';
		} else if (report.health === 'degraded') {
			this.doctorText = `Python Doctor ⚠ ${report.recommendations.length}`;
		} else {
			this.doctorText = 'Python Doctor ⊗';
		}
		this.renderAll();
	}

	private renderAll(): void {
		try {
			if (this.interpreterItem) {
				this.interpreterItem.text = this.interpreterText;
				this.interpreterItem.show();
			}
			if (this.doctorItem) {
				this.doctorItem.text = this.doctorText;
				if (this.doctorHealth === 'missing-python') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.errorBackground');
				} else if (this.doctorHealth === 'degraded') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.warningBackground');
				} else {
					this.doctorItem.backgroundColor = undefined;
				}
				this.doctorItem.show();
			}
		} catch {
			// Guard optional status bar transport failures.
		}
	}

	public getSnapshot(): PythonStatusBarSnapshot {
		const attachedCount = [this.interpreterItem, this.doctorItem].filter(Boolean).length;
		return {
			attachedCount,
			interpreterText: this.interpreterText,
			doctorText: this.doctorText,
			interpreterPath: this.interpreterPath,
			doctorHealth: this.doctorHealth,
		};
	}

	public dispose(): void {
		for (const item of [this.interpreterItem, this.doctorItem]) {
			try {
				item?.dispose();
			} catch {
				// Ignore.
			}
		}
	}
}
