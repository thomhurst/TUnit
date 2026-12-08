# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-08** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock verification workflows, including creation, setup and invocation where applicable:

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 281.99 ns     | 5.359 ns     | 8.021 ns     | 1512 B    |
| Imposter        | 162.87 ns     | 3.060 ns     | 2.862 ns     | 1096 B    |
| Mockolate       | 112.29 ns     | 1.871 ns     | 1.658 ns     | 728 B     |
| Moq             | 109,299.63 ns | 1,538.031 ns | 1,284.325 ns | 24324 B   |
| NSubstitute     | 3,504.01 ns   | 59.252 ns    | 55.424 ns    | 10024 B   |
| FakeItEasy      | 3,437.27 ns   | 66.954 ns    | 84.676 ns    | 10506 B   |

<!-- -->

***

### Never[​](#never "Direct link to Never")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 30.96 ns     | 0.289 ns   | 0.241 ns   | 360 B     |
| Imposter        | 80.76 ns     | 1.533 ns   | 1.506 ns   | 616 B     |
| Mockolate       | 42.22 ns     | 0.737 ns   | 0.689 ns   | 384 B     |
| Moq             | 27,541.34 ns | 491.257 ns | 410.222 ns | 6919 B    |
| NSubstitute     | 2,048.88 ns  | 39.950 ns  | 51.946 ns  | 7056 B    |
| FakeItEasy      | 1,740.43 ns  | 11.973 ns  | 9.348 ns   | 5105 B    |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 477.24 ns     | 2.643 ns     | 2.343 ns     | 2528 B    |
| Imposter        | 332.40 ns     | 5.244 ns     | 4.379 ns     | 2288 B    |
| Mockolate       | 236.97 ns     | 4.732 ns     | 4.426 ns     | 1376 B    |
| Moq             | 142,507.84 ns | 2,168.029 ns | 2,027.976 ns | 34890 B   |
| NSubstitute     | 6,249.38 ns   | 85.835 ns    | 76.091 ns    | 16633 B   |
| FakeItEasy      | 6,074.66 ns   | 102.419 ns   | 85.525 ns    | 18703 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-08T02:23:40.724Z*
