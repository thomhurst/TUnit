# SetupTeardownTests Benchmark

> Expensive test fixtures with setup/teardown overhead

Last Updated

This benchmark was automatically generated on **2026-12-27** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

| Framework       | Version | Mean        | Median      | StdDev    |
| --------------- | ------- | ----------- | ----------- | --------- |
| **TUnit**       | 1.95.10 | 424.17 ms   | 424.68 ms   | 7.370 ms  |
| NUnit           | 5.0.0   | 1,031.24 ms | 1,033.81 ms | 32.507 ms |
| MSTest          | 4.5.3   | 933.80 ms   | 915.92 ms   | 33.010 ms |
| xUnit3          | 4.0.4   | 643.82 ms   | 643.08 ms   | 33.898 ms |
| **TUnit (AOT)** | 1.95.10 | 96.58 ms    | 96.57 ms    | 0.346 ms  |
| xUnit3\_AOT     | 4.0.4   | 176.19 ms   | 176.04 ms   | 1.709 ms  |

## 📈 Visual Comparison[​](#-visual-comparison "Direct link to 📈 Visual Comparison")

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares TUnit's performance against NUnit, MSTest, xUnit3, xUnit3\_AOT using identical test scenarios.

***

Methodology

View the [benchmarks overview](/docs/benchmarks/.md) for methodology details and environment information.

*Last generated: 2026-12-27T00:27:43.184Z*
