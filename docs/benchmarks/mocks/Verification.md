# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-11** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock verification workflows, including creation, setup and invocation where applicable:

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 318.67 ns    | 1.516 ns   | 1.266 ns   | 1512 B    |
| Imposter        | 223.52 ns    | 0.755 ns   | 0.669 ns   | 1096 B    |
| Mockolate       | 148.24 ns    | 0.692 ns   | 0.647 ns   | 728 B     |
| Moq             | 88,316.04 ns | 794.523 ns | 704.324 ns | 24324 B   |
| NSubstitute     | 5,052.18 ns  | 31.897 ns  | 29.837 ns  | 10024 B   |
| FakeItEasy      | 4,740.61 ns  | 44.467 ns  | 41.595 ns  | 10506 B   |

<!-- -->

***

### Never[​](#never "Direct link to Never")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 43.29 ns     | 0.255 ns   | 0.239 ns   | 360 B     |
| Imposter        | 111.88 ns    | 0.269 ns   | 0.210 ns   | 616 B     |
| Mockolate       | 58.77 ns     | 1.161 ns   | 1.086 ns   | 384 B     |
| Moq             | 23,093.57 ns | 345.417 ns | 323.104 ns | 6919 B    |
| NSubstitute     | 2,724.89 ns  | 19.117 ns  | 17.882 ns  | 7056 B    |
| FakeItEasy      | 2,477.86 ns  | 10.877 ns  | 9.642 ns   | 5105 B    |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 600.27 ns     | 1.667 ns     | 1.392 ns     | 2528 B    |
| Imposter        | 459.01 ns     | 1.734 ns     | 1.622 ns     | 2288 B    |
| Mockolate       | 312.93 ns     | 0.933 ns     | 0.728 ns     | 1376 B    |
| Moq             | 136,951.85 ns | 1,608.672 ns | 1,504.753 ns | 34890 B   |
| NSubstitute     | 8,466.19 ns   | 50.316 ns    | 42.016 ns    | 16633 B   |
| FakeItEasy      | 8,445.71 ns   | 57.566 ns    | 53.847 ns    | 18703 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-11T02:22:39.513Z*
