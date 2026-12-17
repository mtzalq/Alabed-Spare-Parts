# VERSION_LOG

## v1.38-wip48 PO73/schema17 candidate

Candidate only. Posted editing remains OFF. Real Windows UI and SQL Server migration execution are not verified.

Composition: clean gated47 + schema17 r3 cumulative + Arabic-refusal incremental + tester r3 fixture patch (CairoBoundary rename and variance semantics) + tester schema17 pins already in r3 + ItemMovementRow cancellation incremental + schema17 UI lane + unmodified tester ItemMovementCancellationTests.

UI integration:
- Scoped BusinessDateService reaches production services. Configured business-zone screen defaults and trial-seed dates do not depend on the device zone.
- Dashboard and reports show original and cancellation event rows, not only net totals.
- TopItems uses the history-bearing contract; purchase-return variance history stays visible even when original and reversal net to zero.
- Approximate legacy business dates and unknown event attribution produce visible warnings. ProductCard uses stored cancellation truth, with null explicitly unknown rather than guessed.
- CSV/XLSX exports include history/warnings alongside numeric summary rows.

Verification:
- Full UI-lane gate before adding tester probes: build0 errors; Core323/323; Infrastructure505/505; Printing46/46; Domain42/42.
- Final tree after adding unmodified probes: build0 errors,7 warnings; UI host tests3/3; tester ItemMovementCancellationTests6/6.
- Application project discovers no tests.
- One bounded fresh-prefix Wine smoke attempt stopped at the Wine Mono installer before the app appeared. No actual app pixels, XAML runtime, or Windows fidelity was verified. No retries made.

Schema17 is a candidate frozen shape for review, not a repair for interim candidate databases. No database files are included. Actual SQL Server migration proof remains open. This archive does not alter the delivered clean47 archive.
