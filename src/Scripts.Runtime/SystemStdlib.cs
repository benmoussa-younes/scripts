// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using Scripts.Runtime.Stdlib;

[assembly: InternalsVisibleTo("Scripts.Runtime.Tests")]
[assembly: InternalsVisibleTo("Scripts.App")]
[assembly: InternalsVisibleTo("scripts")]

namespace Scripts.Runtime;

/// <summary>Stdlib implementations that touch the system (stdout/stderr, filesystem, processes, libc).</summary>
internal static class SystemStdlib
{
    public static void Register(Dictionary<string, StdlibImplementation> table)
    {
        SystemOutputFunctions.Register(table);
        SystemFileSystemFunctions.Register(table);
        FileLockFunctions.Register(table);
        TemporaryDirectoryFunctions.Register(table);
        SystemFileSystemEntriesFunctions.Register(table);
        SystemProcessFunctions.Register(table);
        HttpFunctions.Register(table);
        SystemInformationFunctions.Register(table);
        TimeFunctions.Register(table);
        StandardModuleFunctions.Register(table);
        RandomFunctions.Register(table);
        ParallelFunctions.Register(table);
        Crypto.CryptoFunctions.Register(table);
        Crypto.CryptoPqc.Register(table);
        Crypto.CryptoNative.Register(table);
        Crypto.CryptoComposite.Register(table);
    }
}
