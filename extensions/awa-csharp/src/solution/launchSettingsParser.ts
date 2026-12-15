// JSONC-tolerant parser for .NET Properties/launchSettings.json + workspaceState profile selection.

import { existsSync, readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import type { Memento } from '../host/vscodeTypes.ts';

export const STATE_LAUNCH_PROFILES = 'awacode.csharp.launchProfiles';

export interface LaunchProfileInfo {
	name: string;
	commandName: string;
	applicationUrl: string | null;
	applicationUrls: string[];
	launchBrowser: boolean;
	launchUrl: string | null;
	commandLineArgs: string | null;
	environmentVariables: Record<string, string>;
	dotnetRunMessages: boolean;
	workingDirectory: string | null;
	executablePath: string | null;
}

export interface ParsedLaunchSettings {
	filePath: string;
	exists: boolean;
	profiles: LaunchProfileInfo[];
	defaultProfileName: string | null;
	error: string | null;
}

// Strips // line comments, /* */ block comments, and trailing commas while preserving string literals intact.
export function stripJsonCommentsAndTrailingCommas(jsonc: string): string {
	let out = '';
	let i = 0;
	const len = jsonc.length;
	let inString = false;

	while (i < len) {
		const c = jsonc[i];
		if (inString) {
			out += c;
			if (c === '\\' && i + 1 < len) {
				out += jsonc[i + 1];
				i += 2;
				continue;
			}
			if (c === '"') inString = false;
			i++;
			continue;
		}
		if (c === '"') {
			inString = true;
			out += c;
			i++;
			continue;
		}
		if (c === '/' && jsonc[i + 1] === '/') {
			i += 2;
			while (i < len && jsonc[i] !== '\n') i++;
			continue;
		}
		if (c === '/' && jsonc[i + 1] === '*') {
			i += 2;
			while (i < len && !(jsonc[i] === '*' && jsonc[i + 1] === '/')) i++;
			i = Math.min(len, i + 2);
			continue;
		}
		out += c;
		i++;
	}

	// Remove trailing commas before `}` or `]` outside strings
	let cleaned = '';
	inString = false;
	for (let k = 0; k < out.length; k++) {
		const c = out[k];
		if (inString) {
			cleaned += c;
			if (c === '\\' && k + 1 < out.length) {
				cleaned += out[k + 1];
				k++;
				continue;
			}
			if (c === '"') inString = false;
			continue;
		}
		if (c === '"') {
			inString = true;
			cleaned += c;
			continue;
		}
		if (c === ',') {
			let j = k + 1;
			while (j < out.length && /\s/.test(out[j])) j++;
			if (out[j] === '}' || out[j] === ']') {
				continue;
			}
		}
		cleaned += c;
	}

	return cleaned;
}

export function parseLaunchSettingsJson(rawJsonc: string, filePath: string): ParsedLaunchSettings {
	try {
		const cleaned = stripJsonCommentsAndTrailingCommas(rawJsonc);
		const parsed = JSON.parse(cleaned) as {
			profiles?: Record<string, Record<string, unknown>>;
		};
		const profilesObj = parsed?.profiles && typeof parsed.profiles === 'object' ? parsed.profiles : {};
		const profiles: LaunchProfileInfo[] = [];

		for (const [name, rawProfile] of Object.entries(profilesObj)) {
			if (!rawProfile || typeof rawProfile !== 'object') continue;
			const applicationUrl = typeof rawProfile.applicationUrl === 'string' && rawProfile.applicationUrl.trim()
				? rawProfile.applicationUrl.trim()
				: null;
			const applicationUrls = applicationUrl
				? applicationUrl.split(';').map(u => u.trim()).filter(Boolean)
				: [];

			const envVars: Record<string, string> = Object.create(null);
			if (rawProfile.environmentVariables && typeof rawProfile.environmentVariables === 'object') {
				for (const [k, v] of Object.entries(rawProfile.environmentVariables as Record<string, unknown>)) {
					if (v !== undefined && v !== null) {
						envVars[k] = String(v);
					}
				}
			}

			profiles.push({
				name,
				commandName: typeof rawProfile.commandName === 'string' ? rawProfile.commandName : 'Project',
				applicationUrl,
				applicationUrls,
				launchBrowser: Boolean(rawProfile.launchBrowser),
				launchUrl: typeof rawProfile.launchUrl === 'string' ? rawProfile.launchUrl : null,
				commandLineArgs: typeof rawProfile.commandLineArgs === 'string' ? rawProfile.commandLineArgs : null,
				environmentVariables: envVars,
				dotnetRunMessages: Boolean(rawProfile.dotnetRunMessages),
				workingDirectory: typeof rawProfile.workingDirectory === 'string' ? rawProfile.workingDirectory : null,
				executablePath: typeof rawProfile.executablePath === 'string' ? rawProfile.executablePath : null,
			});
		}

		// Prefer first `Project` profile as default
		const defaultProfile = profiles.find(p => p.commandName === 'Project') ?? profiles[0] ?? null;

		return {
			filePath,
			exists: true,
			profiles,
			defaultProfileName: defaultProfile?.name ?? null,
			error: null,
		};
	} catch (err) {
		return {
			filePath,
			exists: true,
			profiles: [],
			defaultProfileName: null,
			error: `Failed to parse launchSettings.json: ${String(err)}`,
		};
	}
}

export function loadProjectLaunchSettings(projectFilePath: string): ParsedLaunchSettings {
	const filePath = join(dirname(resolve(projectFilePath)), 'Properties', 'launchSettings.json');
	if (!existsSync(filePath)) {
		return {
			filePath,
			exists: false,
			profiles: [],
			defaultProfileName: null,
			error: null,
		};
	}
	try {
		return parseLaunchSettingsJson(readFileSync(filePath, 'utf8'), filePath);
	} catch (err) {
		return {
			filePath,
			exists: true,
			profiles: [],
			defaultProfileName: null,
			error: String(err),
		};
	}
}

export function getSavedLaunchProfile(workspaceState: Memento | undefined, projectFilePath: string): string | null {
	const map = workspaceState?.get<Record<string, string>>(STATE_LAUNCH_PROFILES);
	if (!map || typeof map !== 'object') return null;
	return map[resolve(projectFilePath)] ?? null;
}

export async function saveLaunchProfile(
	workspaceState: Memento | undefined,
	projectFilePath: string,
	profileName: string
): Promise<void> {
	if (!workspaceState) return;
	const existing = workspaceState.get<Record<string, string>>(STATE_LAUNCH_PROFILES) ?? {};
	const next = { ...existing, [resolve(projectFilePath)]: profileName };
	await workspaceState.update(STATE_LAUNCH_PROFILES, next);
}

// Splits a commandLineArgs string into argv tokens respecting quotes.
export function splitCommandLineArgs(rawArgs: string | null | undefined): string[] {
	if (!rawArgs || !rawArgs.trim()) return [];
	const tokens: string[] = [];
	let current = '';
	let quote: '"' | '\'' | null = null;
	for (let i = 0; i < rawArgs.length; i++) {
		const c = rawArgs[i];
		if (quote) {
			if (c === '\\' && quote === '"' && i + 1 < rawArgs.length) {
				current += rawArgs[++i];
				continue;
			}
			if (c === quote) {
				quote = null;
				continue;
			}
			current += c;
			continue;
		}
		if (c === '"' || c === '\'') {
			quote = c;
			continue;
		}
		if (/\s/.test(c)) {
			if (current.length > 0) {
				tokens.push(current);
				current = '';
			}
			continue;
		}
		current += c;
	}
	if (current.length > 0) tokens.push(current);
	return tokens;
}
