# Status

Where ToolBelt stands. Updated with every chunk of work; the rules are in [CLAUDE.md](../CLAUDE.md). The review's
full history is in [REVIEW-PLAN.md](../REVIEW-PLAN.md) (round log) and the git tags.

## Next

1. **The fourth pass (done, rounds 58 to 74) and the fifth:** every section re-queued by its last pass goes round again until a pass finds ≤ 1 minor bug.
   As of round 53 all 17 sections are re-queued; the order is in REVIEW-PLAN.md. The cross-cutting rounds (54 to 57)
   are done. Round 58 (IO) found 39 bugs, 7 severe, round 59 (section 14) 27 bugs, 3 severe, and round 60 (section 17)
   22 bugs, none severe, round 61 (section 4) 24 bugs, none severe, round 62 (section 5) 24 bugs, 1 severe, and
   round 63 (section 7) 29 bugs, 5 severe, round 64 (section 13) 16 bugs, none severe, round 65 (section 15)
   25 bugs, 1 severe, round 66 (section 3) 23 bugs, none severe, round 67 (section 1) 14 bugs, 1 severe, and round 68
   (section 6) 10 bugs, 1 severe, and round 69 (section 12) 30 bugs, 1 severe, and round 70 (section 2) 23 bugs, and round 71
   (section 9) 19 bugs, and round 72 (section 10) 24 bugs, 1 severe, and
   round 73 (section 16) 24 bugs, 1 severe, and round 74 (section 11) 20 bugs, none severe, so all seventeen stay
   re-queued. The fifth pass runs in the order in REVIEW-PLAN.md: round 75 (section 8) 24 bugs, 1 severe (a stack
   overflow deleting a deep temp tree), so it stays re-queued; round 76 (section 7) 24 bugs, none severe, so it
   stays re-queued too; round 77 (section 14) 29 bugs, 1 severe (a pending Task hung the graph walkers), so it
   stays re-queued; round 78 (section 12) 19 bugs, none severe, so it stays re-queued; round 79 (section 15) 15 bugs, none severe, so it stays re-queued; round 80 (section 5) 21 bugs, none severe, so it stays re-queued; round 81 (section 10) 15 bugs, 1 severe, so it stays re-queued; round 82 (section 16) 20 bugs, none severe, so it stays re-queued; round 83 (section 1) 14 bugs, none severe, so it stays re-queued; round 84 (section 6) 10 bugs, 1 severe, so it stays re-queued; round 85 (section 4) 23 bugs, 1 severe, so it stays re-queued; round 86 (section 2) 17 bugs, none severe, so it stays re-queued; round 87 (section 3) 13 bugs, none severe, so it stays re-queued; round 88 (section 17) 17 bugs, none severe, so it stays re-queued; round 89 (section 11) 15 bugs, 1 severe, so it stays re-queued; round 90 (section 9) 16 bugs, 1 severe, so it stays re-queued; round 91 (section 13) 11 bugs, 4 severe, so it stays re-queued. The fifth pass is complete; the sixth started with section 13 (round 92, 3 bugs, none severe, so it stays re-queued); round 93 (section 14) 3 bugs, none severe, so it stays re-queued; round 94 (section 8) 4 bugs, 1 severe, so it stays re-queued; round 95 (section 4) 8 bugs, none severe, so it stays re-queued; round 96 (section 9) 6 bugs, 1 severe, so it stays re-queued; round 97 (section 10) 3 bugs, 1 severe, so it stays re-queued; round 98 (section 11) 4 bugs, none severe, so it stays re-queued; round 99 (section 6) 3 bugs, 1 severe, so it stays re-queued; round 100 (section 7) 10 bugs, 2 severe, so it stays re-queued; round 101 (section 5) 9 bugs, none severe, so it stays re-queued; round 102 (section 16) 13 bugs, none severe, so it stays re-queued; round 103 (section 12) 14 bugs, none severe, so it stays re-queued; round 104 (section 2) 17 bugs, none severe, so it stays re-queued; round 105 (section 17) 10 bugs, none severe, so it stays re-queued; round 106 (section 15) 10 bugs, 1 severe, so it stays re-queued; round 107 (section 1) 10 bugs, none severe, so it stays re-queued; round 108 (section 3) 11 bugs, none severe, so it stays re-queued. The sixth pass is complete; the seventh goes 7, 15, 9, 8, 6, 10, 2, 12, 16, 3, 1, 17, 5, 4, 11, 13, 14. Round 109 (section 7) 20 bugs, one severe, so it stays re-queued; round 110 (section 15) 10 bugs, none severe, so it stays re-queued; round 111 (section 9) 13 bugs, 1 severe, so it stays re-queued; round 112 (section 8) 6 bugs, none severe, so it stays re-queued; round 113 (section 6) 5 bugs, 1 severe, so it stays re-queued; round 114 (section 10) 9 bugs, 1 severe, so it stays re-queued; round 115 (section 2) 6 bugs, none severe, so it stays re-queued; round 116 (section 12) 9 bugs, none severe, so it stays re-queued; round 117 (section 16) 6 bugs, none severe, so it stays re-queued; round 118 (section 3) 5 bugs, none severe, so it stays re-queued; round 119 (section 1) 9 bugs, none severe, so it stays re-queued; round 120 (section 17) 10 bugs, none severe, so it stays re-queued; round 121 (section 5) 9 bugs, none severe, so it stays re-queued; round 122 (section 4) 12 bugs, none severe, so it stays re-queued; round 123 (section 11) 4 bugs, none severe, so it stays re-queued; round 124 (section 13) 4 bugs, none severe, so it stays re-queued; round 125 (section 14) 9 bugs, none severe, so it stays re-queued. The seventh pass is complete; the eighth goes 7, 9, 10, 6, 4, 15, 17, 1, 5, 12, 14, 2, 8, 16, 3, 11, 13. Round 126 (section 7) 9 bugs, none severe, so it stays re-queued; round 127 (section 9) 5 bugs, none severe, so it stays re-queued; round 128 (section 10) 6 bugs, 1 severe, so it stays re-queued; round 129 (section 6) 3 bugs, none severe, so it stays re-queued; round 130 (section 4) 6 bugs, none severe, so it stays re-queued; round 131 (section 15) 12 bugs, 1 severe, so it stays re-queued; round 132 (section 17) 8 bugs, none severe, so it stays re-queued; round 133 (section 1) 10 bugs, none severe, so it stays re-queued; round 134 (section 5) 18 bugs, none severe, so it stays re-queued; round 135 (section 12) 9 bugs, none severe, so it stays re-queued; round 136 (section 14) 9 bugs, one severe, so it stays re-queued; round 137 (section 2) 8 bugs, none severe, so it stays re-queued; round 138 (section 8) 8 bugs, 2 severe, so it stays re-queued; round 139 (section 16) 4 bugs, none severe, so it stays re-queued; round 140 (section 3) 6 bugs, 1 severe, so it stays re-queued; round 141 (section 11) 8 bugs, none severe, so it stays re-queued; round 142 (section 13) 12 bugs, none severe, so it stays re-queued, ending the eighth pass; the ninth pass started with section 8, where round 143 found 6 bugs, none severe, so it stays re-queued; round 144 (section 15) 6 bugs, 1 severe, so it stays re-queued; round 145 (section 14) 8 bugs, 1 severe, so it stays re-queued; round 146 (section 3) 8 bugs, none severe, so it stays re-queued; round 147 (section 10) 3 bugs, 1 severe, so it stays re-queued; round 148 (section 5) 13 bugs, none severe, so it stays re-queued; round 149 (section 13) 14 bugs, none severe, so it stays re-queued; round 150 (section 1) 8 bugs, none severe, so it stays re-queued; round 151 (section 7) 20 bugs, 1 severe, so it stays re-queued; round 152 (section 12) 11 bugs, 1 severe, so it stays re-queued; round 153 (section 2) 10 bugs, none severe, so it stays re-queued; round 154 (section 11) 5 bugs, none severe, so it stays re-queued; round 155 (section 17) 5 bugs, none severe, so it stays re-queued; round 156 (section 4) 8 bugs, one severe, so it stays re-queued; round 157 (section 9) 5 bugs, none severe, so it stays re-queued; round 158 (section 16) 5 bugs, none severe, so it stays re-queued; round 159 (section 6) 10 bugs, none severe, so it stays re-queued, ending the ninth pass; round 160 (section 7) 12 bugs, none severe, round 161 (section 12) 4, one severe, round 162 (section 4) 12, two severe, round 163 (section 14) 7, one severe, round 164 (section 15) 8, none severe, and round 165 (section 10) 8, none severe, and round 166 (section 13) 3, none severe, round 167 (section 5) 15, 1 severe, round 168 (section 2) 4, none severe, round 169 (section 6) 3, none severe, round 170 (section 1) 3, none severe, round 171 (section 3) 6, none severe, round 172 (section 8) 4, none severe, round 173 (section 9) 4, none severe, round 174 (section 11) 2, none severe, so section 11 is clean, round 175 (section 16) 10, none severe, and round 176 (section 17) 7, none severe, ending the tenth pass with sixteen sections re-queued; the eleventh pass (same order rule) is 4, 5, 14, 12, 7, 16, 10, 15, 17, 3, 2, 8, 9, 1, 6, 13: round 177 (section 4) 9, none severe; round 178 (section 5) 11, none severe; round 179 (section 14) 2, none severe, so section 14 is clean; round 180 (section 12) 6, none severe; round 181 (section 7) 12, none severe; round 182 (section 16) 6, none severe; round 183 (section 10) 4, none severe; round 184 (section 15) 3, none severe; round 185 (section 17) 5, none severe; round 186 (section 3) 6, none severe; round 187 (section 2) 8, none severe; round 188 (section 8) 12, none severe; round 189 (section 9) 8, none severe; round 190 (section 1) 7, none severe; round 191 (section 6) 4, none severe; round 192 (section 13) 11, one severe (an HttpDownload resume that looped forever); round 193 (section 13, twelfth pass) 6, none severe; round 194 (section 7) 6, none severe; round 195 (section 8) 8, none severe; round 196 (section 5) 11, none severe; round 197 (section 4) 15, none severe; round 198 (section 2) 15, none severe; round 199 (section 9) 4, none severe; round 200 (section 1) 6, none severe; round 201 (section 3) 6, none severe; round 202 (section 12) 8, none severe; round 203 (section 16) 8, none severe; round 204 (section 17) 2, none severe; round 205 (section 6) 1, none severe; round 206 (section 10) 5, none severe; round 207 (section 15) 9, none severe, which ends the twelfth pass; round 208 (section 2) 5, none severe, the first of the thirteenth; round 209 (section 4) 5, none severe; round 210 (section 5) 9, none severe; round 211 (section 15) 13, none severe; round 212 (section 8) 10, none severe; round 213 (section 12) 6, none severe; round 214 (section 16) 6, none severe; round 215 (section 1) 2, none severe; round 216 (section 3) 2, none severe; round 217 (section 7) 10, none severe; round 218 (section 13) 3, none severe; round 219 (section 10) 6, none severe (one documented as a limitation); round 220 (section 9) 4, none severe, which ends the thirteenth pass. Fourteenth pass: round 221 (section 15) 6, none severe; round 222 (section 7) 7, none severe; round 223 (section 8) 3, 1 severe; round 224 (section 5) 5, none severe; round 225 (section 10) 2, none severe, so it is clean; round 226 (section 12) 11, 7 severe (a deep or cyclic AggregateException killed the process from every exception describer). Round 227 (section 16) 7, none severe; round 228 (section 2) 8, none severe; round 229 (section 4) 7, none severe; round 230 (section 9) 13, none severe, plus a machine-dependent timing test; round 231 (section 13) 3, none severe, plus a racy WPF test; round 232 (section 9) 12, none severe; round 233 (section 4) 3, none severe; round 234 (section 13) 2, none severe (clean); round 235 (section 9) 4, none severe; round 236 (section 4) 4, none severe; round 237 (section 9) 1, none severe (clean); round 238 (section 4) 5, none severe; round 239 (section 12) 6, none severe; round 240 (section 8) 4, none severe; round 241 (section 2) 6, none severe; round 242 (section 7) 2, none severe, so it is clean; round 243 (section 16) 7, none severe; round 244 (section 15) 6, none severe; round 245 (section 5) 7, none severe; round 246 (section 4) 6, none severe; round 247 (section 12) 4, none severe; round 248 (section 8) 6, none severe; round 249 (section 2) 6, none severe; round 250 (section 16) 3, none severe; round 251 (section 15) 6, none severe; round 252 (section 5) 5, none severe; round 253 (section 4) 7, none severe; round 254 (section 12) none, so it is clean (records only, no release); round 255 (section 8) 5, none severe; round 256 (section 2) 6, none severe; round 257 (section 16) 4, none severe; round 258 (section 15) 4, none severe; round 259 (section 5) 7, none severe; round 260 (section 4) 4, none severe; round 261 (section 8) 2, none severe, so IO is clean; round 262 (section 2) 5, none severe; round 263 (section 16) 3, none severe; round 264 (section 15) 7, none severe; round 265 (section 5) 4, none severe; round 266 (section 4) 5, none severe; round 267 (section 2) 1, so it is clean; round 268 (section 16) 0, so it is clean (records only); round 269 (section 15) 3, none severe, so it stays re-queued; round 270 (section 5) 4, none severe, so it stays re-queued; round 271 (section 4) 3, none severe, so it stays re-queued; round 272 (section 5, the first of the sixteenth pass) 5, none severe, so it stays re-queued. Round 273 (section 15) 3, none severe, so it stays re-queued. Round 274 (section 4) 1, none severe, so section 4 is clean. Round 275 (section 5) 5, none severe, so it stays re-queued. Round 276 (section 15) 3, none severe, so it stays re-queued. Round 277 (section 5) 6, none severe, so it stays re-queued. Round 278 (section 15) 5, none severe, so it stays re-queued. Round 279 (section 5) 2, none severe, so section 5 is clean. Round 280 (section 15) 2, none severe, so section 15 is clean, and every section with it. Next: a confirmation pass, every section once more, the sections longest since their last review first: 11 (last round 174), 14, 17, 6, 1, 3, 10, 13, 9, 7, 12, 8, 16, 2, 4, 5, 15 (REVIEW-PLAN.md). Round 281 (section 11) 1, none severe, so it stays clean. Round 282 (section 14) 5, none severe, so it re-queues; round 283 fixed the 3 it queued and found 8 more, which round 284 fixed; round 285 found 5 more and fixed them, and confirmed R207-2 (RangeMap's block list renumbers every block per change); round 286 fixed R207-2 (RangeMap is an AVL tree by position now) and 3 more, one severe in its own first fix; round 287 fixed 3 more (the tolerance on System.Numerics values, R125-2's object-keyed paths, Set through a held box); round 288 fixed 8 more, most in round 287's key rule (a path's key is now the one written as the token), plus Vector<T> tolerance, NaN components on .NET Framework and an exact spanning-tree total; round 289 fixed 2 (Set into a read-only dictionary, Complex and NFloat keys), none severe, so section 14 is clean; round 290 fixed 2 in section 17 (a smooth shrunk PlotPictureBox drawn up to 0.9 px off, Ctrl+LineFeed accepted), so it is clean; round 291 fixed 2 in section 6 (EstimateTextWidth's wide characters are now Unicode 15.0's East_Asian_Width W and F list), so it is clean; round 292 fixed 4 in section 1 (PidController's terms and integral now carry an unbounded exponent in place of the overflow fallbacks), so it is re-queued; round 293 fixed 2 more there (FirstOrderLag's input share when dt/τ underflows; KalmanFilter1D's P + Q past double.MaxValue), so it is clean; round 294 fixed 2 in section 3 (the F tails where y = d2/(d1·x + d2) falls below the normal range; counts past .NET Framework's array limit), so it is clean. Round 295 fixed 3 in section 10 (undefined enum values accepted by ConcurrentPipeline, Jitter and RetryPolicy), so it is re-queued; round 296 fixed 3 more there (PeriodicWorker's loop taking over the thread that completes its work; Retry's cancelled last attempt; ProcessRunner's line-ending doc), so it stays re-queued; round 297 fixed 7 more (Retry and AsyncEvent taking over the completing thread; ProcessRunner's Encoding overridden by a byte order mark; Hedged's cancel and doc; Throttle.TimeUntilNext after a clock step back; FireAndForget's doc); round 298 fixed 3 more (PeriodicWorker's Dispose from a custom delay; TaskRace resuming in a loser's thread; WithTimeout's fractional milliseconds); round 299 fixed 6 more (the same truncation in PeriodicWorker, Hedged, Retry and CreateLinkedTimeout; ConcurrentPipeline.CompleteAsync resuming in the consumer's thread; Retry's default delay with a negative value); round 300 fixed 1 (ProcessRunner reported a timeout for a child that exited on time when a slow line callback left its output unread in the pipe, the likely cause of R297-1), so section 10 is clean; round 301 fixed 3 in section 13 (PortCheck said false for "localhost" with a listener on 127.0.0.1 alone; CreateIncremental's PlatformNotSupportedException for SHA-3; Encrypt's OutOfMemoryException near the largest array), so it is re-queued; round 302 fixed 5 more (TcpLineClient's "localhost" connect, as PortCheck's; hash and HMAC objects left undisposed on a null argument; Hmac's null key reported as the text; ConstantTime.Equals binding other types to object.Equals), so it stays re-queued; round 303 fixed 5 more (two connections to a server on both loopbacks, now one address after another 250 ms apart; .NET Framework's DNS parameter name; SecretsFile.LoadOrCreate and Hashing's file overloads on paths that can't name a file; a U+FEFF after bad bytes taken for a BOM), so it stays re-queued; round 304 fixed 6 more (the 250 ms between addresses now capped by the timeout, a NUL in the host, TcpLineClient's socket left open when a custom encoding threw, HttpDownload destinations the file system refuses, AuthenticatedEncryption's argument order), so it stays re-queued; round 305 fixed 2 (a Content-Range in another unit taken as bytes, a malformed one reported as missing), so section 13 is clean; round 306 fixed 1 in section 9 (Summarize's Sum and Mean hung on the order when a group held a NaN or an infinity), so it stays clean; round 307 fixed 6 in section 7 (PdfWriter's page-number label drawn over the body and switchable after layout, table columns with no least width, ConfigBinder dropping every key for a root it can't bind into, SettingsStore.Update unable to mend an unwritable Value, two doc faults), so it re-queues; round 308 fixed 5 more (SettingsStore decoding forgivingly after a byte-order mark, round 307's too-wide PDF tables refused rather than split into column groups, PageNumbers refused after a bare NewPage), so it re-queues again; round 309 fixed 3 more (round 308's column-group label stranded at a page foot, "24:00:00" bound as 24 days, numbers followed by NULs accepted), so it re-queues once more; round 310 fixed 3 more (Markdown code spans losing edge spaces around tabs or no-break spaces, a '+' refused in the colon duration form, "-0s" refused where "-00:00:00" gave zero), so it re-queues again; round 311 fixed 4 more (PdfWriter's one-point slack at the top of a page, ToPdf drawing a title taller than the page, a unit-form duration that truncates to TimeSpan's ends refused, a space after '-' refused in the colon form), so it re-queues again; round 312 fixed 5 more (MarkdownReport list items whose nested marker led into a rule or fence, Bold and Italic with U+0085 or VT at an edge, table cells losing edge white space and U+2028, Comparison not flagging changes from infinity or to and from NaN, and a doubled '+' with signed formats), so it re-queues again; round 313 fixed 4 more in that round's own changes (Comparison's sign hidden by an exponent or label, a '+' still doubled after a label, a zero judged by the wrong format section, and a nested list marker before a tab or five spaces making indented code), so it re-queues again; round 314 fixed 5 more (Comparison now reads the change's sign from the format, as the currency format, digits in labels and a section's own '-' fooled the text search; and a list item's continuation line led by a tab or four spaces became a fence, heading or code), so it re-queues again; round 315 fixed 3 more (a long-precision standard format such as "G0017" taken as custom in Comparison, an enum name binding the wrong member when two differ only in case, and noncharacters written raw to HTML), so it re-queues again; round 316 fixed 2 (enum names matched ignoring case by the runtime's own tables, so one bound on .NET 8 and was refused on .NET Framework, and a code block's language hint read back changed when it held escapes or entities), so section 7 is clean. Round 317 fixed 1 in section 12 (ConsoleSpinner measured a zero-width joiner and whatever followed it as no width, so conjuncts counted short and a colour sequence after one was cut in half), so it is clean. Round 318 fixed 4 in section 8 (ZipUtils checked neither an entry's CRC-32 nor its size, so a damaged entry extracted as good, replacing a good file, and a truncated one extracted short; AtomicFile's read-only backup failed with a message naming the target; and TimestampedName's tenth name sorted before its second), so it re-queues. Round 319 fixed 4 more there (JsonLines appended onto a last line without its newline, losing both records; DirectoryUtils.Copy read a file link's own time, not its target's, for IfNewer and PreserveTimestamps; TarUtils let a PAX time out of range escape as ArgumentOutOfRangeException or OverflowException; and FileWatcher reported Changed for a deleted folder), so it re-queues again. Round 320 fixed 9 more there (FileWatcher lost the edit in an edit then a rename, a regression from round 319's folder fix; a restart reported a pending Created for a file deleted while stopped, a pending Deleted for one put back, and a pending rename whose target was deleted; TarUtils let an old GNU sparse entry escape as NotSupportedException and did not document .NET 8's base-256 limit; AtomicFile could not write through a file symbolic link and JsonFile.Save replaced the link; TempFile threw IOException for an extension too long), so it re-queues again. Next: 8, 16, 2, 4, 5, 15, then the R294-1 sweep.

## Built

- **The library** (2026-09-25 to 2026-10-05): 29+ divisions in the core plus the Windows, WPF and WinForms
  satellites. The README's Layout is the inventory.
- **The review** (2026-10-07 onward): 320 rounds, released as v0.1.0 to v0.56.0 and v2026.11.13.0 onward. Three full passes over all 17
  sections, two rounds on flaky tests and the incomplete beta/gamma harness, and four cross-cutting rounds (round 54,
  throwing callbacks: 36 bugs, 2 severe; round 55, cancellation and dispose races: 17 bugs, 2 severe, both a Ctrl+C
  handler letting a token callback's exception escape; round 56, non-finite and extreme numerics: 34 bugs, 2 severe,
  both hangs on data near MaxValue; round 57, the whole suite on .NET Framework 4.8: 4 bugs, none severe). The fourth
  pass began with IO (round 58: 39 bugs, 7 severe, mostly junction swaps mid-operation, the tar guard and names
  ending in a dot).
- **Checks every round passes:** the full verify (core 4883 tests, Windows 244, WPF 293, WinForms 148,
  MathChecks 40 and ConsumerSmoke on net8.0, net48 and net8.0-windows at v2026.12.8.7), the overflow-checked build with no failures (since round 48), and the special
  functions against mpmath (graded in condition-number units).
- **.NET Framework 4.8:** since round 57 the whole core suite compiles and passes there (3079 tests; net8-only
  types' tests are guarded out).

## Not built

- No NuGet publishing: packages are attached to GitHub releases only.
- No contributions: issues and PRs are off.

## Job sizes

- `scripts/verify.sh`: about 13 minutes (rounds 223 to 226: the core suite 560 to 660 s, with one test,
  StatisticsReview146Tests.TwoSampleT_PooledDfPastIntMax, alone about 50 s; build under a minute, the other suites
  under a minute each; measured 2026-11-12 it was 3 minutes). The core suite writes its log only when it ends. Some tests start
  processes, use the clipboard or time themselves, so a busy machine can make them flaky (see Lessons).
- `scripts/checked-build.sh`: about 2.5 minutes, a full non-incremental build of the core plus the core suite.
- `scripts/net48.sh` for one section: under a minute (Text, Identifiers, Enums, Guards: 309 tests in 2 s). Every
  folder: about 4 minutes (build about 1 minute, tests 168 s).
- Memory: a few core image tests (PNG and BMP size limits) each allocate an image buffer of about 2 GB, near the
  largest array; the peak hasn't been measured. `ArrayPoolScope_LongerThanThePoolKeeps_IsClearedAndNotPooled`
  allocates a 1 GB array. Nothing else needs more than a few GB. No GPU. On a heavily loaded machine the verify took
  over 10 minutes, and a few timing tests (the not-quadratic checks, Snowflake's one-second clock stall, the 300 ms
  ProcessRunner timeouts, 20,000 echoes in 30 s) failed at HEAD as well; re-run them alone on a quieter machine.

## Lessons

Written as rules a future session can apply.

**Testing and reviews**
- An unawaited `Check.ThrowsAsync` is discarded and checks nothing (round 165's ForEachAsync test did, until a
  warnings sweep after round 237). CS4014 is now an error in every test project. The test projects' other warnings
  show only on a from-scratch build (`dotnet build ToolBelt.sln -c Release --no-incremental`), which is at 0; check
  it now and then, since the incremental verify build can hide them.
- Reference values: hand-computed literals are wrong often enough that tests grade against independent references
  (SciPy, mpmath, Math.NET, naive implementations). SciPy 1.12's `savgol_coeffs` is itself wrong at high orders;
  mpmath `betainc`/`gammainc` stall at huge parameters (use series at high precision or `quad`). A difference of
  `loggamma` at huge arguments needs more digits than the argument has (B(½, 5e299) needs `mp.dps` past 300).
- Subnormal inputs: build them from their bits (`BitConverter.Int64BitsToDouble`), not from decimal strings. .NET
  Framework's `double.Parse` reads "1.4866e-320" as 3008·2^-1074, not 3009. That was a false finding in round 87. It
  is also a lead for the core parsers that call `double.Parse` on netstandard2.0 (Configuration, CsvBinder,
  EngineeringNotation, UnitConvert, ByteSize, PropertyPath and others): check them at subnormals in their sections.
- A fix can break a cross-check in another suite. Run MathChecks every round.
- Perf regression tests must be sized so the old code clearly fails (5-10x the limit), including on one slow core.
- A stack-overflow fail-first test kills the test process (exit 127, "Stack overflow."). Count that as the failure.
- To make a name ending in a dot or space in a test, prefix `\\?\` to a path that is already full: `Path.GetFullPath`
  itself drops the dot, so the test silently writes the plain name twice.
- .NET Framework's reflection can return a type's members in a different order on its first `GetFields` or
  `GetProperties` than later. Never pair two reads by index unless the list is sorted; a test of it needs a type no
  other test touches.
- A swap-race test (a folder replaced by a junction mid-operation) must swap after the check it targets, e.g. from a
  filter callback on a file inside that folder; swapping earlier is caught by the old once-per-folder check.
- Some fail-first tests only fail where the bug lives: on .NET Framework, in the checked build, or under one-core
  affinity. Say so in the test's comment.
- .NET Framework's own `MakeGenericType` overflows the stack building a type about 8,000 generic levels deep, so a
  deep-nesting test runs at 5,000 there.
- Windows PowerShell 5.1 passes a native argument's embedded quotes raw and has no reliable escape: don't build a
  quoted command line inside one argument (coverlet's `--targetargs`); run an exe that needs no arguments instead.
- To check a build leaks no local paths, grep the DLL for the repo folder's name: the PDB path is the usual leak, and
  `PathMap` in Directory.Build.props maps it to `/_/` for Release builds.
- `Check.Close` passes NaN against NaN but must fail when only one side is NaN (fixed in round 18); write any new
  tolerance helper the same way.
- Timing-sensitive tests (pause/race, job objects) flake under load. Widen margins or remove the race; don't retry.
  A "not quadratic" check of single-threaded work times the process's processor time, not the wall clock, which a busy
  machine stretches (SignalReview241 and WindowsReview276 failed that way at round 318).
- When a fix rewrites an algorithm (streaming instead of buffering, a new clipper), run the whole suite before
  writing up: old guard tests catch what the rewrite gave up. Streaming PNG decode into a pre-allocated image broke
  the "tiny file claiming a huge image" guard, and only the full verify showed it.
- Check a reviewer's numerical "fix" against the whole computation before applying it: the suggested sin² form for
  Biquad's (1 − cos)/2 was more accurate alone but broke the exact unity DC gain the rounded poles were matched to.
- Grade a filter cascade against the same sections run in double-double, not against a second double design: that
  isolates the cascade's own rounding, which is what section ordering changes.
- A fail-first test must reach the code it targets: a serializer can build its own instance of a test type first,
  so make only the target instance misbehave (round 54's get-only collection test passed at HEAD until then).
- A race that loses only sometimes (a timer against a delay) needs many instances in one test: 200 probes failed
  every run on the old code where one probe passed.
- `net48.sh` takes whole folders, and every folder compiles there since round 57. Keep it so: a test of a
  net8-only type goes under `#if !NETFRAMEWORK`, and a test uses portable APIs (`TestPlatform.IsWindows`, LINQ
  `SequenceEqual`, no index-from-end). A test folder that uses another's helpers needs both on the command line.
- On .NET Framework, `ZipArchive` refuses to write names with ':' or NUL and throws reading them: build such archives
  by patching the name bytes over a placeholder.
- A cancellation test should check `CancellationToken == caller's token`, not just the exception type: four types
  passed type-only tests for many rounds while handing out an internal linked token.
- Start a test's cancel from the event it races (the server has the request), not from a timer started before the
  call: on a starved core the timer wins before anything happens (BUGLIST 52-2).
- A test's trigger can behave differently on .NET Framework: its response stream held back a partial body, so a
  cancel from `OnProgress` never fired there and the test failed for the wrong reason.
- A helper copied into many files carries its bug into all of them: Pow2Scale's uncapped exponent hung 11 types.
  When a copied helper is fixed, grep for every copy.
- Probe every numeric entry point at ±MaxValue, a flat range there, and the subnormal range: a scaling loop or a
  span that overflows to ∞ hangs rather than throws, and `(a + b) / 2` overflows or loses the low bit.
- Grade geometry against exact rational arithmetic (BigInteger on the doubles' binary expansions), not against a
  second floating-point formula. A double reference hid both the wrong-edge pick and the near-half rounding.
- A sum that must survive huge values cancelling needs a renormalised double-double (TwoSum, then hi + lo folded
  back): one Neumaier compensation term carries the cancelled rounding error and loses whatever small value follows.
- Divide after multiplying when a step can be subnormal (`s * dx / 3`, not `s * (dx / 3)`), and test the "obvious"
  branches with values just past a tolerance: a near-double root, a near-singular pivot, an ulp-wide bin.

**.NET and C#**
- .NET Framework's invariant casing doesn't map the ǅ/ǈ/ǋ/ǲ digraphs, the Kelvin sign, ſ or µ; net8 does.
  `Uri.EscapeDataString` there throws past 65,519 characters, and `new Random()` there is seeded from the clock.
- The overflow-checked build needs `--no-incremental`, and can't be built in place with a different
  `BaseIntermediateOutputPath` (duplicate attributes). `(uint)x >= (uint)n` bounds checks throw under checked
  arithmetic; wrap them in `unchecked`.
- Finite-overflow fixes: compute plainly, and only when the result is non-finite with finite inputs redo it scaled,
  so ordinary results stay bit-identical. Check "not finite", not `IsInfinity` (∞·0 = NaN).
- Data on an offset (timestamps, 1e9 + small spread): centre on a pivot (the first value, or the mean) before sums of
  squares, regressions or differences of means, and base any round-off floor on the spread, not the magnitude. The
  test data should be multiples of the offset's ulp, so the shifted data are an exact reference.
- `Check.Close` is absolute: grade large or tiny references with a relative tolerance (`tol * |expected|`).
- Significant-digit rounding: round the shortest round-trip ("R") digits and parse once. On .NET Framework "R" can
  drop a digit, so fall back to G17 when it doesn't round-trip.
- A `params IReadOnlyList<T>[]` overload beats `IReadOnlyList<IReadOnlyList<T>>` for a single `List<List<T>>`.
- `SemaphoreSlim` can grant a slot instead of honouring a cancellation that races a `Release`: after a cancellable
  `WaitAsync` used for dispose, recheck the disposed flag and hand the slot back.
- WPF `Matrix.HasInverse` treats |det| < ~2.2e-15 as singular. WPF tests need an STA thread
  (`FileDropBehaviorTests.RunSta`); dispatcher tests pump with `Dispatcher.PushFrame`.
- WinForms `MenuBuilder.Menu(...)` defers its items until `Build()`.
- Windows clipboard calls need an STA thread and a retry on `OpenClipboard`. Shell links round-trip only up to 260
  characters. Junction tests use `cmd /c mklink /J` (fully qualify `System.Diagnostics.Process`; the tests have a
  `Process` namespace).
- Clipboard tests self-skip when `OpenClipboard` is refused (access denied in some non-interactive sessions), so a
  green run there proves nothing about the clipboard: test the parsing (`DecodeDropFiles`, `DecodeDib`) on byte
  arrays as well.
- Kernel object names match `Local\`, `Global\` and `Session\<n>\` case-sensitively; `local\x` names a missing
  directory.

**Tooling**
- `scripts/checked-build.sh` only reuses a worktree holding its `.toolbelt-checked-wt` marker (added in round 51);
  a scratch worktree made before then is refused until it is removed or the marker is added by hand.
- A script's exit code must come from what it ran, not from grepping the output: a crashed run prints no FAIL line.
- One build or test project at a time on Windows: overlapping builds deadlock on `obj` locks. The scripts disable
  the MSBuild server so a lingering one can't make a shell look hung.
- PowerShell scripts that forward arguments parse `$args` by hand: a `[CmdletBinding()]` param block eats `--` and
  turns `-v` into `-Verbose`.
- From Git Bash, `$TEMP` is a Windows path and globs under it don't expand; use `$(cygpath -u "$TEMP")`.
- Edit scripts: write Python files with the Write tool, not Bash heredocs (they mangle quotes, backslashes and
  non-ASCII). The Write tool turns a single-backslash `\uXXXX` into the literal character, so double the backslash
  for C# escapes. Python text mode on Windows writes CRLF; the repo is LF.
- Statistics keeps four copies of the special functions (drop-in law). After editing one, splice the change into
  the others; a test checks they agree.
