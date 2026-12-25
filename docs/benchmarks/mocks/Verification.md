# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-25** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock verification workflows, including creation, setup and invocation where applicable:

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 407.31 ns    | 4.446 ns   | 4.159 ns   | 1512 B    |
| Imposter        | 244.31 ns    | 4.825 ns   | 4.513 ns   | 1096 B    |
| Mockolate       | 176.16 ns    | 3.372 ns   | 3.608 ns   | 728 B     |
| Moq             | 65,447.68 ns | 677.741 ns | 633.959 ns | 24314 B   |
| NSubstitute     | 5,245.46 ns  | 43.895 ns  | 41.060 ns  | 10024 B   |
| FakeItEasy      | 4,316.14 ns  | 68.718 ns  | 64.279 ns  | 10501 B   |

<!-- -->

***

### Never[​](#never "Direct link to Never")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 52.36 ns     | 0.879 ns   | 0.823 ns   | 360 B     |
| Imposter        | 131.11 ns    | 2.560 ns   | 2.846 ns   | 616 B     |
| Mockolate       | 72.25 ns     | 1.423 ns   | 1.851 ns   | 384 B     |
| Moq             | 16,611.39 ns | 155.564 ns | 137.903 ns | 6914 B    |
| NSubstitute     | 2,813.72 ns  | 37.658 ns  | 33.383 ns  | 7056 B    |
| FakeItEasy      | 2,276.59 ns  | 29.865 ns  | 27.936 ns  | 5118 B    |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean         | Error        | StdDev       | Allocated |
| --------------- | ------------ | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 725.99 ns    | 8.465 ns     | 7.918 ns     | 2528 B    |
| Imposter        | 534.01 ns    | 10.472 ns    | 10.284 ns    | 2288 B    |
| Mockolate       | 396.01 ns    | 1.916 ns     | 1.793 ns     | 1376 B    |
| Moq             | 99,272.63 ns | 1,073.766 ns | 1,004.401 ns | 34882 B   |
| NSubstitute     | 9,131.73 ns  | 34.599 ns    | 30.671 ns    | 16633 B   |
| FakeItEasy      | 7,957.28 ns  | 37.892 ns    | 35.445 ns    | 18715 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-25T02:19:46.868Z*
