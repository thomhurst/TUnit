# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 291.2 ns     | 4.36 ns   | 4.08 ns   | 1216 B    |
| Imposter        | 244.3 ns     | 2.49 ns   | 2.33 ns   | 848 B     |
| Mockolate       | 224.0 ns     | 4.28 ns   | 4.93 ns   | 832 B     |
| Moq             | 120,664.2 ns | 747.89 ns | 662.99 ns | 13573 B   |
| NSubstitute     | 3,718.2 ns   | 24.23 ns  | 22.66 ns  | 8008 B    |
| FakeItEasy      | 3,840.1 ns   | 26.80 ns  | 25.07 ns  | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 401.3 ns     | 2.70 ns   | 2.53 ns   | 1400 B    |
| Imposter        | 238.2 ns     | 2.64 ns   | 2.47 ns   | 896 B     |
| Mockolate       | 215.4 ns     | 3.76 ns   | 3.51 ns   | 896 B     |
| Moq             | 125,210.2 ns | 612.73 ns | 543.17 ns | 13982 B   |
| NSubstitute     | 4,080.9 ns   | 32.01 ns  | 28.37 ns  | 8584 B    |
| FakeItEasy      | 4,725.5 ns   | 32.48 ns  | 30.39 ns  | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-02T02:27:12.716Z*
