# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-31** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock verification workflows, including creation, setup and invocation where applicable:

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 539.44 ns     | 3.390 ns     | 3.171 ns     | 1512 B    |
| Imposter        | 309.61 ns     | 5.137 ns     | 4.805 ns     | 1096 B    |
| Mockolate       | 250.41 ns     | 2.122 ns     | 1.985 ns     | 728 B     |
| Moq             | 139,615.35 ns | 1,499.286 ns | 1,329.078 ns | 24307 B   |
| NSubstitute     | 6,847.06 ns   | 36.290 ns    | 33.946 ns    | 10024 B   |
| FakeItEasy      | 6,827.72 ns   | 24.537 ns    | 21.752 ns    | 10514 B   |

<!-- -->

***

### Never[​](#never "Direct link to Never")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 65.29 ns     | 1.304 ns   | 2.284 ns   | 360 B     |
| Imposter        | 158.83 ns    | 2.951 ns   | 2.761 ns   | 616 B     |
| Mockolate       | 91.93 ns     | 1.069 ns   | 0.892 ns   | 384 B     |
| Moq             | 35,459.81 ns | 176.397 ns | 165.002 ns | 6917 B    |
| NSubstitute     | 3,706.19 ns  | 17.107 ns  | 14.285 ns  | 7056 B    |
| FakeItEasy      | 3,305.40 ns  | 17.895 ns  | 16.739 ns  | 5113 B    |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean          | Error      | StdDev     | Allocated |
| --------------- | ------------- | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 986.63 ns     | 7.904 ns   | 7.393 ns   | 2528 B    |
| Imposter        | 634.14 ns     | 9.552 ns   | 8.935 ns   | 2288 B    |
| Mockolate       | 556.64 ns     | 3.236 ns   | 2.869 ns   | 1376 B    |
| Moq             | 207,051.95 ns | 850.757 ns | 795.799 ns | 34882 B   |
| NSubstitute     | 12,552.79 ns  | 66.353 ns  | 62.066 ns  | 16746 B   |
| FakeItEasy      | 12,136.77 ns  | 18.016 ns  | 15.044 ns  | 18711 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-31T02:20:01.515Z*
