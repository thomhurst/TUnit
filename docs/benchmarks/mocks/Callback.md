# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 372.2 ns     | 3.53 ns   | 2.95 ns   | 1216 B    |
| Imposter        | 251.4 ns     | 1.97 ns   | 1.64 ns   | 848 B     |
| Mockolate       | 232.0 ns     | 1.49 ns   | 1.39 ns   | 832 B     |
| Moq             | 204,082.1 ns | 701.76 ns | 656.43 ns | 13519 B   |
| NSubstitute     | 4,636.1 ns   | 62.66 ns  | 58.61 ns  | 8008 B    |
| FakeItEasy      | 4,931.2 ns   | 24.43 ns  | 20.40 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 504.3 ns     | 4.41 ns   | 3.91 ns   | 1400 B    |
| Imposter        | 275.9 ns     | 2.05 ns   | 1.81 ns   | 896 B     |
| Mockolate       | 282.6 ns     | 3.63 ns   | 3.40 ns   | 896 B     |
| Moq             | 212,936.1 ns | 836.98 ns | 782.91 ns | 13990 B   |
| NSubstitute     | 5,406.2 ns   | 36.98 ns  | 34.59 ns  | 8584 B    |
| FakeItEasy      | 5,914.7 ns   | 26.27 ns  | 21.93 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-01T02:25:53.443Z*
