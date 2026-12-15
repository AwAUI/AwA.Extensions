// Live Status Bar Three-Piece Suite (matching C# Dev Kit UX 1:1):
// 1. "Debug Any CPU" (buildConfiguration + optional TFM) -> awacode.csharp.selectConfiguration
// 2. "解决方案: <fileName> (项目: <count>)" -> awacode.csharp.selectSolution
// 3. "C# Doctor" (or "C# Doctor ⊗ <errors> ⚠ <warnings>") -> awacode.csharp.doctor

import { basename } from 'node:path';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { StatusBarItem } from '../host/vscodeTypes.ts';
import type { CSharpDoctorReport } from '../server/serverDetector.ts';
import type { WorkspaceModelSnapshot } from '../solution/workspaceModel.ts';

export interface StatusBarStateSnapshot {
	attachedCount: number;
	configurationText: string;
	solutionText: string;
	doctorText: string;
	errorCount: number;
	warningCount: number;
	doctorHealth: CSharpDoctorReport['health'] | 'unknown';
}

export class CSharpStatusBarManager {
	private readonly runtime: HostRuntime;
	private readonly configItem: StatusBarItem | undefined;
	private readonly solutionItem: StatusBarItem | undefined;
	private readonly doctorItem: StatusBarItem | undefined;

	private configurationText = 'Debug Any CPU';
	private solutionText = '解决方案: 无 (项目: 0)';
	private doctorText = 'C# Doctor';
	private errorCount = 0;
	private warningCount = 0;
	private doctorHealth: CSharpDoctorReport['health'] | 'unknown' = 'unknown';

	constructor(runtime: HostRuntime) {
		this.runtime = runtime;
		const left = runtime.vscode.StatusBarAlignment?.Left ?? 1;

		this.configItem = runtime.safeCreateStatusBarItem(left, 102);
		if (this.configItem) {
			this.configItem.command = 'awacode.csharp.selectConfiguration';
			this.configItem.tooltip = '切换 .NET 构建配置与目标框架 (Select Build Configuration / TFM)';
		}

		this.solutionItem = runtime.safeCreateStatusBarItem(left, 101);
		if (this.solutionItem) {
			this.solutionItem.command = 'awacode.csharp.selectSolution';
			this.solutionItem.tooltip = '切换活动解决方案 (Select Active Solution)';
		}

		this.doctorItem = runtime.safeCreateStatusBarItem(left, 100);
		if (this.doctorItem) {
			this.doctorItem.command = 'awacode.csharp.doctor';
			this.doctorItem.tooltip = '运行 C# & .NET 环境诊断 (Run C# Doctor)';
		}

		this.renderAll();
	}

	public updateFromWorkspace(snapshot: WorkspaceModelSnapshot | null): void {
		const cfg = snapshot?.selectedConfiguration ?? this.runtime.getSettings().buildConfiguration;
		const tfm = snapshot?.selectedTargetFramework ?? this.runtime.getSettings().targetFramework;
		this.configurationText = tfm ? `${cfg} Any CPU (${tfm})` : `${cfg} Any CPU`;

		if (snapshot?.activeSolution) {
			const fileName = basename(snapshot.activeSolution.filePath);
			const projCount = snapshot.activeSolution.projects.length;
			this.solutionText = `解决方案: ${fileName} (项目: ${projCount})`;
		} else {
			const projCount = snapshot?.projects.length ?? 0;
			this.solutionText = `解决方案: 无 (项目: ${projCount})`;
		}

		this.renderAll();
	}

	public updateDiagnostics(errorCount: number, warningCount: number): void {
		this.errorCount = Math.max(0, errorCount);
		this.warningCount = Math.max(0, warningCount);
		this.rebuildDoctorText();
		this.renderAll();
	}

	public updateFromDoctor(report: CSharpDoctorReport): void {
		this.doctorHealth = report.health;
		if (report.health === 'missing-sdk' && this.errorCount === 0) {
			this.errorCount = 1;
		} else if (report.health === 'degraded' && this.warningCount === 0) {
			this.warningCount = Math.max(1, report.recommendations.length);
		} else if (report.health === 'healthy' && report.recommendations.length === 0) {
			this.errorCount = 0;
			this.warningCount = 0;
		}
		this.rebuildDoctorText();
		this.renderAll();
	}

	private rebuildDoctorText(): void {
		if (this.errorCount > 0 || this.warningCount > 0) {
			this.doctorText = `C# Doctor ⊗ ${this.errorCount} ⚠ ${this.warningCount}`;
		} else if (this.doctorHealth === 'healthy') {
			this.doctorText = 'C# Doctor ✓';
		} else {
			this.doctorText = 'C# Doctor';
		}
	}

	private renderAll(): void {
		try {
			if (this.configItem) {
				this.configItem.text = this.configurationText;
				this.configItem.show();
			}
			if (this.solutionItem) {
				this.solutionItem.text = this.solutionText;
				this.solutionItem.show();
			}
			if (this.doctorItem) {
				this.doctorItem.text = this.doctorText;
				if (this.errorCount > 0) {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.errorBackground');
				} else if (this.warningCount > 0 || this.doctorHealth === 'degraded') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.warningBackground');
				} else {
					this.doctorItem.backgroundColor = undefined;
				}
				this.doctorItem.show();
			}
		} catch {
			// Guard optional status bar transport errors cleanly.
		}
	}

	public getSnapshot(): StatusBarStateSnapshot {
		const attachedCount = [this.configItem, this.solutionItem, this.doctorItem].filter(Boolean).length;
		return {
			attachedCount,
			configurationText: this.configurationText,
			solutionText: this.solutionText,
			doctorText: this.doctorText,
			errorCount: this.errorCount,
			warningCount: this.warningCount,
			doctorHealth: this.doctorHealth,
		};
	}

	public dispose(): void {
		for (const item of [this.configItem, this.solutionItem, this.doctorItem]) {
			try {
				item?.dispose();
			} catch {
				// Ignore.
			}
		}
	}
}
