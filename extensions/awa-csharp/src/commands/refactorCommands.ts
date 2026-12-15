// Registers all 8 C# refactoring & code generation commands backed by csharpRefactorEngine.

import { readFileSync } from 'node:fs';
import type { HostRuntime } from '../host/vscodeSafe.ts';
import {
	addMissingUsingText,
	convertNamespaceStyleText,
	extractInterfaceText,
	generateConstructorText,
	generateXmlDocText,
	implementInterfaceText,
	organizeUsingsText,
	resolveNamespaceCandidatesForSymbol,
	toggleAsyncMethodText,
} from '../refactor/csharpRefactorEngine.ts';
import type { CSharpWorkspaceModel } from '../solution/workspaceModel.ts';
import {
	extractIdentifierAtPosition,
	findEnclosingType,
	parseCSharpDocument,
	type CSharpTypeDecl,
} from '../utils/csharpAstLite.ts';

export interface WorkspaceCSharpIndex {
	symbolToNamespaces: Map<string, string[]>;
	namespaceToTypes: Map<string, Set<string>>;
	interfaces: CSharpTypeDecl[];
}

export function indexWorkspaceCSharpSymbols(
	workspaceModel: CSharpWorkspaceModel,
	workspaceRoots: string[],
	openDocuments?: ReadonlyArray<{ languageId: string; getText(): string }>
): WorkspaceCSharpIndex {
	const symbolToNamespaces = new Map<string, string[]>();
	const namespaceToTypes = new Map<string, Set<string>>();
	const interfaces: CSharpTypeDecl[] = [];

	function ingestSource(src: string): void {
		const parsed = parseCSharpDocument(src);
		const ns = parsed.namespaceDecl?.name ?? '';
		for (const t of parsed.types) {
			if (t.kind === 'interface') {
				interfaces.push(t);
			}
			if (ns) {
				let list = symbolToNamespaces.get(t.name);
				if (!list) {
					list = [];
					symbolToNamespaces.set(t.name, list);
				}
				if (!list.includes(ns)) list.push(ns);

				let set = namespaceToTypes.get(ns);
				if (!set) {
					set = new Set<string>();
					namespaceToTypes.set(ns, set);
				}
				set.add(t.name);
			}
		}
	}

	const csFiles = workspaceModel.findAllCSharpFiles(workspaceRoots, 400);
	for (const file of csFiles) {
		try {
			ingestSource(readFileSync(file, 'utf8'));
		} catch {
			// Skip unreadable files.
		}
	}

	for (const doc of openDocuments ?? []) {
		if (doc.languageId === 'csharp') {
			ingestSource(doc.getText());
		}
	}

	return { symbolToNamespaces, namespaceToTypes, interfaces };
}

interface RefactorCommandArgs {
	targetUri?: string;
	cursorLine?: number;
	cursorCharacter?: number;
	members?: string[];
	symbol?: string;
	namespace?: string;
	interfaceName?: string;
	nonInteractive?: boolean;
}

export function registerRefactorCommands(
	runtime: HostRuntime,
	workspaceModel: CSharpWorkspaceModel
): void {
	const { vscode, context } = runtime;

	async function resolveTarget(args?: RefactorCommandArgs) {
		const resolved = await runtime.getActiveDocument(args?.targetUri);
		if (!resolved) {
			await runtime.notify('warning', 'No active C# document found.');
			return undefined;
		}
		const cursorLine = typeof args?.cursorLine === 'number'
			? args.cursorLine
			: (resolved.editor?.selection?.active?.line ?? 0);
		const cursorCharacter = typeof args?.cursorCharacter === 'number'
			? args.cursorCharacter
			: (resolved.editor?.selection?.active?.character ?? 0);
		return { ...resolved, cursorLine, cursorCharacter };
	}

	// 1. Organize Usings
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.organizeUsings', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as RefactorCommandArgs | undefined;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const settings = runtime.getSettings();
			const idx = indexWorkspaceCSharpSymbols(
				workspaceModel,
				runtime.getWorkspaceRoots(),
				vscode.workspace.textDocuments
			);

			const res = organizeUsingsText(target.document.getText(), {
				sortSystemFirst: settings.sortSystemUsingsFirst,
				removeUnused: settings.removeUnusedUsingsOnOrganize,
				workspaceNamespaceTypes: idx.namespaceToTypes,
			});

			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Organize Usings: kept=${res.keptCount}, removed=${res.removedCount}, applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 2. Convert Namespace Style
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.convertNamespaceStyle', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as RefactorCommandArgs | undefined;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const res = convertNamespaceStyleText(target.document.getText());
			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Convert Namespace Style: ${res.fromStyle} -> ${res.toStyle}, applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 3. Generate Constructor
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.generateConstructor', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as RefactorCommandArgs | undefined;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const source = target.document.getText();
			const parsed = parseCSharpDocument(source);
			const enclosing = findEnclosingType(parsed, target.cursorLine);
			if (!enclosing) {
				await runtime.notify('warning', 'No enclosing C# type declaration found.');
				return { ok: false, reason: 'no-enclosing-type' };
			}

			const eligible = enclosing.members.filter(
				m => (m.kind === 'field' || m.kind === 'property') && !m.isStatic
			);
			if (eligible.length === 0) {
				await runtime.notify('info', `Type '${enclosing.name}' has no instance fields or properties.`);
				return { ok: false, reason: 'no-members', typeName: enclosing.name };
			}

			let selectedMemberNames: string[] | undefined = args?.members;
			if (!selectedMemberNames && !args?.nonInteractive) {
				const picked = await vscode.window.showQuickPick(
					eligible.map(m => ({
						label: m.name,
						description: `${m.type} (${m.kind})`,
						picked: true,
					})),
					{
						title: `Generate Constructor for ${enclosing.name}`,
						placeHolder: 'Select fields/properties to initialize',
						canPickMany: true,
					}
				);
				if (!picked || picked.length === 0) {
					return { ok: false, cancelled: true };
				}
				selectedMemberNames = picked.map(p => p.label);
			}

			const settings = runtime.getSettings();
			const res = generateConstructorText(source, {
				cursorLine: target.cursorLine,
				selectedMemberNames,
				generateNullChecks: settings.generateNullChecksInConstructors,
			});

			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Generate Constructor for ${res.typeName}: members=[${res.memberNames.join(', ')}], applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 4. Generate XML Documentation Comment
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.generateXmlDoc', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as RefactorCommandArgs | undefined;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const res = generateXmlDocText(target.document.getText(), target.cursorLine);
			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Generate XML Doc: target=${res.targetKind} ${res.targetName}, applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 5. Extract Interface
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.extractInterface', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as RefactorCommandArgs | undefined;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const res = extractInterfaceText(target.document.getText(), target.cursorLine, {
				interfaceName: args?.interfaceName,
			});
			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Extract Interface: ${res.interfaceName} (${res.extractedMembers.length} members), applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 6. Implement Interface
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.implementInterface', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as RefactorCommandArgs | undefined;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const idx = indexWorkspaceCSharpSymbols(
				workspaceModel,
				runtime.getWorkspaceRoots(),
				vscode.workspace.textDocuments
			);

			const res = implementInterfaceText(target.document.getText(), target.cursorLine, idx.interfaces);
			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Implement Interface: added=[${res.addedMembers.join(', ')}], applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 7. Add Missing Using
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.addMissingUsing', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as RefactorCommandArgs | undefined;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const source = target.document.getText();
			const symbol = args?.symbol
				?? extractIdentifierAtPosition(source, target.cursorLine, target.cursorCharacter)
				?? '';
			if (!symbol) {
				await runtime.notify('warning', 'Place the cursor on a C# type symbol to resolve its namespace.');
				return { ok: false, reason: 'no-symbol-at-cursor' };
			}

			const idx = indexWorkspaceCSharpSymbols(
				workspaceModel,
				runtime.getWorkspaceRoots(),
				vscode.workspace.textDocuments
			);
			const candidates = resolveNamespaceCandidatesForSymbol(symbol, idx.symbolToNamespaces);
			if (candidates.length === 0) {
				await runtime.notify('info', `No namespace found for symbol '${symbol}'.`);
				return { ok: false, reason: 'not-found', symbol, candidates: [] };
			}

			let chosenNs = args?.namespace;
			if (!chosenNs && candidates.length > 1 && !args?.nonInteractive) {
				const picked = await vscode.window.showQuickPick(
					candidates.map(ns => ({ label: `using ${ns};`, description: symbol, ns })),
					{
						title: `Add Missing Using for '${symbol}'`,
						placeHolder: 'Select namespace to import',
					}
				);
				if (!picked) {
					return { ok: false, cancelled: true, symbol, candidates };
				}
				chosenNs = picked.ns;
			}

			const settings = runtime.getSettings();
			const res = addMissingUsingText(source, symbol, {
				preferredNamespace: chosenNs ?? candidates[0],
				workspaceSymbolToNamespaces: idx.symbolToNamespaces,
				sortSystemFirst: settings.sortSystemUsingsFirst,
			});

			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Add Missing Using (${symbol}): ns=${res.resolvedNamespace}, applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);

	// 8. Toggle Async / Sync Method
	context.subscriptions.push(
		vscode.commands.registerCommand('awacode.csharp.toggleAsyncMethod', async (rawArgs?: unknown) => {
			const args = (rawArgs && typeof rawArgs === 'object' ? rawArgs : undefined) as RefactorCommandArgs | undefined;
			const target = await resolveTarget(args);
			if (!target) return { ok: false, reason: 'no-active-document' };

			const settings = runtime.getSettings();
			const res = toggleAsyncMethodText(target.document.getText(), target.cursorLine, {
				sortSystemFirst: settings.sortSystemUsingsFirst,
			});

			let applied = false;
			if (res.changed) {
				applied = await runtime.applyFullDocumentEdit(target.document, res.text);
			}
			runtime.log(`Toggle Async Method (${res.methodName}): ${res.direction}, applied=${applied}`);
			return { ok: true, applied, ...res };
		})
	);
}
