# v3.0.2 benchmarks

- Baseline: v2.1.1, measured in the same run
- Roslyn server: 5.13.0-1.26514.10
- Repository: jellyfin v12.4
- Date: 2026-12-03
- Raw measurements: [results.json](results.json)

```text

BenchmarkDotNet v0.16.0-preview.2, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Max, 1 CPU, 14 logical and 14 physical cores
Memory: 36 GB Total, 10,65 GB Available
.NET SDK 11.0.100
  [Host] : .NET 11.0.0 (11.0.0, 11.0.26.53018), Arm64 RyuJIT armv8.0-a
  base   : .NET 11.0.0 (11.0.0, 11.0.26.53018), Arm64 RyuJIT armv8.0-a
  head   : .NET 11.0.0 (11.0.0, 11.0.26.53018), Arm64 RyuJIT armv8.0-a

LaunchCount=3  RunStrategy=Monitoring  UnrollFactor=1  

```

| Type                  | Method               | Job  | InvocationCount | IterationCount | WarmupCount |          Mean |      StdDev |        Median |          Max |          P95 | Median ratio | MannWhitney(10%) |
| --------------------- | -------------------- | ---- | --------------- | -------------- | ----------- | ------------: | ----------: | ------------: | -----------: | -----------: | -----------: | ---------------- |
| DiagnosticsBenchmarks | File                 | base | Default         | 20             | 3           |     1.0782 ms |   0.4724 ms |     0.9705 ms |     3.231 ms |     1.298 ms |         1.00 | Baseline         |
| DiagnosticsBenchmarks | File                 | head | Default         | 20             | 3           |     1.2366 ms |   0.5586 ms |     1.1012 ms |     3.676 ms |     1.481 ms |         1.13 | Same             |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| EditBenchmarks        | RenamePreview        | base | Default         | 20             | 3           |   509.0467 ms | 105.1331 ms |   442.4280 ms |   760.516 ms |   692.336 ms |         1.00 | Baseline         |
| EditBenchmarks        | RenamePreview        | head | Default         | 20             | 3           |   516.0149 ms | 103.5609 ms |   451.7349 ms |   762.801 ms |   705.896 ms |         1.02 | Same             |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | DefinitionAtPosition | base | Default         | 20             | 3           |     0.8558 ms |   0.4599 ms |     0.7628 ms |     2.869 ms |     1.216 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | DefinitionAtPosition | head | Default         | 20             | 3           |     1.1599 ms |   0.6565 ms |     0.9936 ms |     4.568 ms |     1.522 ms |         1.30 | Slower           |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| SearchBenchmarks      | Query                | base | Default         | 20             | 3           |     5.6797 ms |   0.9537 ms |     5.4057 ms |     8.864 ms |     7.232 ms |         1.00 | Baseline         |
| SearchBenchmarks      | Query                | head | Default         | 20             | 3           |     7.0278 ms |   0.7329 ms |     6.7547 ms |     8.772 ms |     8.562 ms |         1.25 | Slower           |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| DiagnosticsBenchmarks | ProjectSummary       | base | Default         | 20             | 3           |    40.1101 ms |   1.0101 ms |    39.9359 ms |    44.651 ms |    41.750 ms |         1.00 | Baseline         |
| DiagnosticsBenchmarks | ProjectSummary       | head | Default         | 20             | 3           |    31.5117 ms |   4.9293 ms |    30.7480 ms |    67.851 ms |    34.129 ms |         0.77 | Faster           |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | Definition           | base | Default         | 20             | 3           |     4.2073 ms |   0.9364 ms |     3.9726 ms |     7.501 ms |     6.557 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | Definition           | head | Default         | 20             | 3           |     4.3146 ms |   0.9469 ms |     4.0496 ms |     8.117 ms |     5.422 ms |         1.02 | Same             |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| SearchBenchmarks      | Outline              | base | Default         | 20             | 3           |     5.0133 ms |   0.5900 ms |     4.9096 ms |     6.880 ms |     6.040 ms |         1.00 | Baseline         |
| SearchBenchmarks      | Outline              | head | Default         | 20             | 3           |     5.1249 ms |   0.8557 ms |     4.9912 ms |     8.100 ms |     6.479 ms |         1.02 | Same             |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | References           | base | Default         | 20             | 3           |     9.4042 ms |   1.2467 ms |     9.1716 ms |    17.524 ms |    10.701 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | References           | head | Default         | 20             | 3           |    10.5187 ms |   0.8987 ms |    10.2350 ms |    13.502 ms |    12.804 ms |         1.12 | Same             |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| SearchBenchmarks      | MissingMember        | base | Default         | 20             | 3           |    15.9974 ms |   1.0492 ms |    15.8674 ms |    20.444 ms |    17.721 ms |         1.00 | Baseline         |
| SearchBenchmarks      | MissingMember        | head | Default         | 20             | 3           |    18.9288 ms |   1.1209 ms |    18.7122 ms |    22.237 ms |    21.005 ms |         1.18 | Slower           |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | Callers              | base | Default         | 20             | 3           |    42.1144 ms |   2.4557 ms |    41.5374 ms |    49.357 ms |    46.013 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | Callers              | head | Default         | 20             | 3           |    34.9516 ms |   5.0713 ms |    33.4273 ms |    63.330 ms |    39.487 ms |         0.80 | Faster           |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| SearchBenchmarks      | MisspelledType       | base | Default         | 20             | 3           |    13.7349 ms |   0.7648 ms |    13.6021 ms |    15.701 ms |    15.113 ms |         1.00 | Baseline         |
| SearchBenchmarks      | MisspelledType       | head | Default         | 20             | 3           |    17.5497 ms |   1.1192 ms |    17.3377 ms |    20.244 ms |    19.643 ms |         1.27 | Slower           |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | Reads                | base | Default         | 20             | 3           |    31.0409 ms |  12.6157 ms |    28.1552 ms |    88.633 ms |    39.977 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | Reads                | head | Default         | 20             | 3           |    33.1797 ms |  13.6849 ms |    29.4704 ms |    93.039 ms |    38.570 ms |         1.05 | Same             |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| SearchBenchmarks      | AmbiguousName        | base | Default         | 20             | 3           |    33.3830 ms |   2.3445 ms |    32.8852 ms |    44.106 ms |    35.950 ms |         1.00 | Baseline         |
| SearchBenchmarks      | AmbiguousName        | head | Default         | 20             | 3           |    32.6198 ms |   2.7213 ms |    31.9796 ms |    42.862 ms |    36.282 ms |         0.97 | Same             |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | Writes               | base | Default         | 20             | 3           |    30.1662 ms |  10.4985 ms |    27.3852 ms |    76.489 ms |    36.939 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | Writes               | head | Default         | 20             | 3           |    31.7474 ms |   9.7888 ms |    29.0724 ms |    74.104 ms |    36.821 ms |         1.06 | Same             |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | Callees              | base | Default         | 20             | 3           |   105.5396 ms |  24.4681 ms |   105.7974 ms |   141.032 ms |   139.914 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | Callees              | head | Default         | 20             | 3           |    15.7219 ms |   1.3373 ms |    15.4034 ms |    22.860 ms |    17.787 ms |         0.15 | Faster           |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | Source               | base | Default         | 20             | 3           |     7.1247 ms |   0.9167 ms |     6.8605 ms |    10.626 ms |     8.861 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | Source               | head | Default         | 20             | 3           |     7.1931 ms |   0.7800 ms |     6.9771 ms |     9.905 ms |     8.793 ms |         1.02 | Same             |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | Members              | base | Default         | 20             | 3           |     9.1414 ms |   0.9888 ms |     8.8456 ms |    12.829 ms |    11.405 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | Members              | head | Default         | 20             | 3           |     9.2055 ms |   0.9102 ms |     8.9893 ms |    12.752 ms |    11.189 ms |         1.02 | Same             |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | Subtypes             | base | Default         | 20             | 3           |    10.1319 ms |   0.7933 ms |     9.9496 ms |    13.820 ms |    10.994 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | Subtypes             | head | Default         | 20             | 3           |    11.2084 ms |   0.6312 ms |    11.1173 ms |    12.809 ms |    12.382 ms |         1.12 | Same             |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | Impact               | base | Default         | 20             | 3           |    45.2714 ms |   3.0404 ms |    45.1763 ms |    54.230 ms |    50.565 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | Impact               | head | Default         | 20             | 3           |    37.0355 ms |   6.1713 ms |    35.5132 ms |    64.620 ms |    41.514 ms |         0.79 | Faster           |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| NavigationBenchmarks  | Bulk                 | base | Default         | 20             | 3           |    44.2031 ms |   2.4717 ms |    43.5894 ms |    51.092 ms |    48.658 ms |         1.00 | Baseline         |
| NavigationBenchmarks  | Bulk                 | head | Default         | 20             | 3           |    37.0509 ms |   6.9049 ms |    35.0263 ms |    67.306 ms |    48.536 ms |         0.80 | Faster           |
|                       |                      |      |                 |                |             |               |             |               |              |              |              |                  |
| StartupBenchmarks     | Load                 | base | 1               | 5              | 1           | 3,892.6497 ms |  58.4994 ms | 3,885.5421 ms | 4,003.551 ms | 3,981.721 ms |         1.00 | Baseline         |
| StartupBenchmarks     | Load                 | head | 1               | 5              | 1           | 3,908.8508 ms |  38.0063 ms | 3,914.6978 ms | 3,989.024 ms | 3,949.844 ms |         1.01 | Same             |
