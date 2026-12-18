# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-18** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock verification workflows, including creation, setup and invocation where applicable:

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 433.55 ns     | 8.563 ns     | 14.069 ns    | 1512 B    |
| Imposter        | 305.33 ns     | 6.011 ns     | 9.359 ns     | 1096 B    |
| Mockolate       | 206.89 ns     | 4.065 ns     | 5.829 ns     | 728 B     |
| Moq             | 121,905.28 ns | 2,399.264 ns | 3,034.302 ns | 24324 B   |
| NSubstitute     | 6,820.40 ns   | 133.890 ns   | 131.498 ns   | 10024 B   |
| FakeItEasy      | 6,697.49 ns   | 87.280 ns    | 72.883 ns    | 10506 B   |

<!-- -->

***

### Never[​](#never "Direct link to Never")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 65.98 ns     | 1.313 ns   | 1.562 ns   | 360 B     |
| Imposter        | 158.83 ns    | 0.545 ns   | 0.484 ns   | 616 B     |
| Mockolate       | 80.71 ns     | 0.421 ns   | 0.393 ns   | 384 B     |
| Moq             | 30,361.62 ns | 594.102 ns | 729.611 ns | 6919 B    |
| NSubstitute     | 3,889.87 ns  | 25.136 ns  | 19.625 ns  | 7056 B    |
| FakeItEasy      | 3,487.79 ns  | 13.243 ns  | 11.058 ns  | 5105 B    |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 842.46 ns     | 5.408 ns     | 4.794 ns     | 2528 B    |
| Imposter        | 654.76 ns     | 5.059 ns     | 4.732 ns     | 2288 B    |
| Mockolate       | 446.45 ns     | 3.120 ns     | 2.918 ns     | 1376 B    |
| Moq             | 188,802.30 ns | 1,676.829 ns | 1,486.466 ns | 34890 B   |
| NSubstitute     | 12,082.16 ns  | 44.889 ns    | 35.047 ns    | 16801 B   |
| FakeItEasy      | 10,939.79 ns  | 121.219 ns   | 107.458 ns   | 18703 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-18T02:21:10.858Z*
