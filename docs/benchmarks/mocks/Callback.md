# Callback Benchmark

> Callback registration and execution — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-16** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Callback registration and execution:

| Library         | Mean        | Error       | StdDev      | Allocated |
| --------------- | ----------- | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 339.2 ns    | 6.75 ns     | 11.27 ns    | 1216 B    |
| Imposter        | 293.4 ns    | 5.79 ns     | 9.98 ns     | 848 B     |
| Mockolate       | 219.5 ns    | 4.33 ns     | 8.84 ns     | 848 B     |
| Moq             | 68,654.9 ns | 1,335.15 ns | 1,736.07 ns | 13573 B   |
| NSubstitute     | 4,607.6 ns  | 92.10 ns    | 119.75 ns   | 8008 B    |
| FakeItEasy      | 4,690.3 ns  | 92.94 ns    | 117.54 ns   | 7549 B    |

<!-- -->

***

### with args[​](#with-args "Direct link to with args")

| Library         | Mean        | Error       | StdDev    | Allocated |
| --------------- | ----------- | ----------- | --------- | --------- |
| **TUnit.Mocks** | 486.7 ns    | 9.36 ns     | 12.81 ns  | 1400 B    |
| Imposter        | 280.2 ns    | 5.60 ns     | 9.36 ns   | 896 B     |
| Mockolate       | 297.4 ns    | 4.97 ns     | 4.65 ns   | 912 B     |
| Moq             | 76,611.9 ns | 1,002.34 ns | 888.55 ns | 13989 B   |
| NSubstitute     | 5,011.2 ns  | 99.58 ns    | 114.68 ns | 8584 B    |
| FakeItEasy      | 5,778.2 ns  | 114.62 ns   | 112.58 ns | 9624 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for callback registration and execution.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-16T02:20:13.572Z*
