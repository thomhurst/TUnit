# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-09** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 315.3 ns    | 6.06 ns   | 6.49 ns   | 1216 B    |
| Imposter        | 232.9 ns    | 4.55 ns   | 5.92 ns   | 848 B     |
| Mockolate       | 191.8 ns    | 3.80 ns   | 5.32 ns   | 848 B     |
| Moq             | 35,610.3 ns | 269.53 ns | 238.93 ns | 13564 B   |
| NSubstitute     | 3,613.7 ns  | 60.38 ns  | 56.48 ns  | 8008 B    |
| FakeItEasy      | 3,287.9 ns  | 65.74 ns  | 123.47 ns | 7542 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 447.4 ns    | 2.25 ns   | 2.11 ns   | 1400 B    |
| Imposter        | 269.1 ns    | 3.19 ns   | 2.98 ns   | 896 B     |
| Mockolate       | 239.5 ns    | 2.78 ns   | 2.60 ns   | 912 B     |
| Moq             | 37,725.0 ns | 404.49 ns | 378.36 ns | 13980 B   |
| NSubstitute     | 4,114.4 ns  | 30.91 ns  | 28.92 ns  | 8584 B    |
| FakeItEasy      | 4,233.0 ns  | 23.50 ns  | 21.98 ns  | 9638 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-09T02:28:32.293Z*
