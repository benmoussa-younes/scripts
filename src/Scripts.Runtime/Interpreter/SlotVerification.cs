// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

#if SCRIPTS_VERIFY_SLOTS
namespace Scripts.Runtime.Interpreter;

internal static class SlotVerification
{
    public static void Check(Scope scope, string name, Binding? binding)
    {
        if (!ReferenceEquals(scope.Find(name), binding))
        {
            throw new InvalidOperationException($"slot mismatch for {name}");
        }
    }
}
#endif
