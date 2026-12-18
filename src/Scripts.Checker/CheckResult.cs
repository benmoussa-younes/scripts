// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using Scripts.Core;

namespace Scripts.Checker;

/// <summary>Static semantic diagnostics of a loaded program: errors block execution, warnings never do.</summary>
public sealed record CheckResult(IReadOnlyList<Diagnostic> Errors, IReadOnlyList<Diagnostic> Warnings, EffectManifest Effects);
