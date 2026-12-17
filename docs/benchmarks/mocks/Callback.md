# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-17** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 294.6 ns    | 5.37 ns   | 5.02 ns   | 1216 B    |
| Imposter        | 204.1 ns    | 1.43 ns   | 1.34 ns   | 848 B     |
| Mockolate       | 182.2 ns    | 2.47 ns   | 2.31 ns   | 848 B     |
| Moq             | 55,623.7 ns | 305.87 ns | 271.15 ns | 13577 B   |
| NSubstitute     | 3,530.0 ns  | 60.07 ns  | 50.16 ns  | 8008 B    |
| FakeItEasy      | 3,614.1 ns  | 32.03 ns  | 28.39 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 387.4 ns    | 2.73 ns     | 2.55 ns     | 1400 B    |
| Imposter        | 235.7 ns    | 4.60 ns     | 4.30 ns     | 896 B     |
| Mockolate       | 214.5 ns    | 2.10 ns     | 1.97 ns     | 912 B     |
| Moq             | 60,777.3 ns | 1,197.77 ns | 1,230.02 ns | 13993 B   |
| NSubstitute     | 3,804.6 ns  | 30.61 ns    | 27.14 ns    | 8584 B    |
| FakeItEasy      | 4,450.0 ns  | 81.56 ns    | 76.29 ns    | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-17T02:19:17.479Z*
