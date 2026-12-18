// SPDX-FileCopyrightText: 2026 Younes BENMOUSSA <younes.benmoussa@bit-crafts.com>
// SPDX-License-Identifier: GPL-3.0-or-later

// Entry point of the scripts binary (DESIGN §9). All real work lives in ScriptsApplication so it can be tested in-process.
return Scripts.App.ScriptsApplication.Run(args);
