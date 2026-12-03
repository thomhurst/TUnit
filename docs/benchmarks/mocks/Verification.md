# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-03** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock verification workflows, including creation, setup and invocation where applicable:

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 401.64 ns     | 7.675 ns     | 7.179 ns     | 1512 B    |
| Imposter        | 238.70 ns     | 1.946 ns     | 1.725 ns     | 1096 B    |
| Mockolate       | 215.16 ns     | 3.081 ns     | 2.882 ns     | 712 B     |
| Moq             | 151,591.66 ns | 1,339.552 ns | 1,118.587 ns | 24314 B   |
| NSubstitute     | 5,643.83 ns   | 60.893 ns    | 56.960 ns    | 10024 B   |
| FakeItEasy      | 4,535.60 ns   | 66.855 ns    | 62.537 ns    | 10501 B   |

<!-- -->

***

### Never[​](#never "Direct link to Never")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 48.59 ns     | 0.494 ns   | 0.462 ns   | 360 B     |
| Imposter        | 117.80 ns    | 0.619 ns   | 0.579 ns   | 616 B     |
| Mockolate       | 62.96 ns     | 0.569 ns   | 0.504 ns   | 368 B     |
| Moq             | 38,090.27 ns | 174.539 ns | 154.724 ns | 6914 B    |
| NSubstitute     | 2,803.92 ns  | 30.171 ns  | 28.222 ns  | 7056 B    |
| FakeItEasy      | 2,174.82 ns  | 33.609 ns  | 31.438 ns  | 5118 B    |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean          | Error      | StdDev     | Allocated |
| --------------- | ------------- | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 708.71 ns     | 8.258 ns   | 7.321 ns   | 2528 B    |
| Imposter        | 490.20 ns     | 6.802 ns   | 6.363 ns   | 2288 B    |
| Mockolate       | 374.07 ns     | 7.309 ns   | 9.243 ns   | 1360 B    |
| Moq             | 195,744.93 ns | 787.758 ns | 736.869 ns | 34991 B   |
| NSubstitute     | 9,324.44 ns   | 130.428 ns | 122.003 ns | 16633 B   |
| FakeItEasy      | 7,921.86 ns   | 157.750 ns | 147.559 ns | 18795 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-03T02:26:00.215Z*
