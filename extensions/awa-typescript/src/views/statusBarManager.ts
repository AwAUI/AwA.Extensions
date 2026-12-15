// Live Status Bar Manager for AwA TypeScript & JavaScript:
// - Runtime/PM badge: "TS <version> (<pm>)" -> awacode.typescript.selectPackageManager
// - Doctor badge: "TS Doctor ✓" / "TS Doctor ⚠" -> awacode.typescript.doctor

import type { HostRuntime } from '../host/vscodeSafe.ts';
import type { StatusBarItem } from '../host/vscodeTypes.ts';
import type { TypeScriptDoctorReport } from '../server/tsToolingDetector.ts';
import type { TsWorkspaceSnapshot } from '../workspace/packageWorkspace.ts';

export interface TsStatusBarSnapshot {
	attachedCount: number;
	runtimeText: string;
	doctorText: string;
	typescriptVersion: string | null;
	packageManager: string;
	doctorHealth: TypeScriptDoctorReport['health'] | 'unknown';
}

export class TypeScriptStatusBarManager {
	private readonly runtime: HostRuntime;
	private readonly runtimeItem: StatusBarItem | undefined;
	private readonly doctorItem: StatusBarItem | undefined;

	private typescriptVersion: string | null = null;
	private packageManager = 'npm';
	private runtimeText = 'TS · npm';
	private doctorText = 'TS Doctor';
	private doctorHealth: TypeScriptDoctorReport['health'] | 'unknown' = 'unknown';

	constructor(runtime: HostRuntime) {
		this.runtime = runtime;
		const left = runtime.vscode.StatusBarAlignment?.Left ?? 1;

		this.runtimeItem = runtime.safeCreateStatusBarItem(left, 98);
		if (this.runtimeItem) {
			this.runtimeItem.command = 'awacode.typescript.selectPackageManager';
			this.runtimeItem.tooltip = 'TypeScript 版本与包管理器 — 点击切换 (Select Package Manager)';
		}

		this.doctorItem = runtime.safeCreateStatusBarItem(left, 97);
		if (this.doctorItem) {
			this.doctorItem.command = 'awacode.typescript.doctor';
			this.doctorItem.tooltip = '运行 TypeScript & Node 环境诊断 (Run TypeScript Doctor)';
		}

		this.renderAll();
	}

	public updateFromWorkspace(snapshot: TsWorkspaceSnapshot | null): void {
		this.typescriptVersion = snapshot?.typescriptVersion ?? null;
		this.packageManager = snapshot?.packageManager.packageManager ?? 'npm';
		this.runtimeText = this.typescriptVersion
			? `TS ${this.typescriptVersion} (${this.packageManager})`
			: `TS (${this.packageManager})`;
		this.renderAll();
	}

	public updateFromDoctor(report: TypeScriptDoctorReport): void {
		this.doctorHealth = report.health;
		if (report.workspace.typescriptVersion && !this.typescriptVersion) {
			this.typescriptVersion = report.workspace.typescriptVersion;
			this.runtimeText = `TS ${this.typescriptVersion} (${this.packageManager})`;
		}
		if (report.health === 'healthy') {
			this.doctorText = 'TS Doctor ✓';
		} else if (report.health === 'degraded') {
			this.doctorText = `TS Doctor ⚠ ${report.recommendations.length}`;
		} else {
			this.doctorText = 'TS Doctor ⊗';
		}
		this.renderAll();
	}

	private renderAll(): void {
		try {
			if (this.runtimeItem) {
				this.runtimeItem.text = this.runtimeText;
				this.runtimeItem.show();
			}
			if (this.doctorItem) {
				this.doctorItem.text = this.doctorText;
				if (this.doctorHealth === 'missing-runtime') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.errorBackground');
				} else if (this.doctorHealth === 'degraded') {
					this.doctorItem.backgroundColor = this.runtime.createThemeColor('statusBarItem.warningBackground');
				} else {
					this.doctorItem.backgroundColor = undefined;
				}
				this.doctorItem.show();
			}
		} catch {
			// Ignore optional status bar transport failures.
		}
	}

	public getSnapshot(): TsStatusBarSnapshot {
		const attachedCount = [this.runtimeItem, this.doctorItem].filter(Boolean).length;
		return {
			attachedCount,
			runtimeText: this.runtimeText,
			doctorText: this.doctorText,
			typescriptVersion: this.typescriptVersion,
			packageManager: this.packageManager,
			doctorHealth: this.doctorHealth,
		};
	}

	public dispose(): void {
		for (const item of [this.runtimeItem, this.doctorItem]) {
			try {
				item?.dispose();
			} catch {
				// Ignore.
			}
		}
	}
}
