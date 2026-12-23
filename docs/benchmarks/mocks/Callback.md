# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-23** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 443.5 ns    | 6.35 ns   | 5.94 ns   | 1216 B    |
| Imposter        | 299.8 ns    | 3.12 ns   | 2.77 ns   | 848 B     |
| Mockolate       | 282.3 ns    | 2.82 ns   | 2.64 ns   | 848 B     |
| Moq             | 79,841.1 ns | 736.93 ns | 689.32 ns | 13573 B   |
| NSubstitute     | 4,707.6 ns  | 17.64 ns  | 15.64 ns  | 8008 B    |
| FakeItEasy      | 4,865.8 ns  | 16.81 ns  | 14.90 ns  | 7537 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 567.8 ns    | 2.78 ns   | 2.47 ns   | 1400 B    |
| Imposter        | 323.2 ns    | 2.60 ns   | 2.30 ns   | 896 B     |
| Mockolate       | 322.9 ns    | 2.33 ns   | 2.06 ns   | 912 B     |
| Moq             | 86,164.4 ns | 630.07 ns | 589.36 ns | 13989 B   |
| NSubstitute     | 5,427.9 ns  | 43.24 ns  | 38.33 ns  | 8584 B    |
| FakeItEasy      | 6,072.9 ns  | 33.20 ns  | 29.43 ns  | 9631 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-23T02:21:15.608Z*
