# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-05** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 207.0 ns    | 3.54 ns   | 3.31 ns   | 1216 B    |
| Imposter        | 147.3 ns    | 1.52 ns   | 1.42 ns   | 848 B     |
| Mockolate       | 121.2 ns    | 0.97 ns   | 0.91 ns   | 832 B     |
| Moq             | 55,400.6 ns | 630.77 ns | 526.73 ns | 13577 B   |
| NSubstitute     | 2,210.7 ns  | 25.40 ns  | 22.52 ns  | 8008 B    |
| FakeItEasy      | 2,249.6 ns  | 10.34 ns  | 8.63 ns   | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 272.4 ns    | 1.76 ns   | 1.56 ns   | 1400 B    |
| Imposter        | 164.9 ns    | 1.39 ns   | 1.30 ns   | 896 B     |
| Mockolate       | 145.5 ns    | 1.34 ns   | 1.19 ns   | 896 B     |
| Moq             | 58,405.3 ns | 540.94 ns | 479.53 ns | 13992 B   |
| NSubstitute     | 2,504.2 ns  | 5.87 ns   | 5.21 ns   | 8584 B    |
| FakeItEasy      | 2,913.5 ns  | 16.64 ns  | 14.75 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-05T02:21:06.912Z*
