# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2027-01-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock verification workflows, including creation, setup and invocation where applicable:

| Library         | Mean         | Error        | StdDev       | Allocated |
| --------------- | ------------ | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 335.27 ns    | 6.574 ns     | 6.457 ns     | 1512 B    |
| Imposter        | 224.34 ns    | 3.507 ns     | 2.929 ns     | 1096 B    |
| Mockolate       | 149.65 ns    | 2.308 ns     | 2.158 ns     | 728 B     |
| Moq             | 91,404.35 ns | 1,185.128 ns | 1,108.570 ns | 24324 B   |
| NSubstitute     | 5,008.65 ns  | 25.149 ns    | 21.000 ns    | 10024 B   |
| FakeItEasy      | 5,152.50 ns  | 102.647 ns   | 100.813 ns   | 10506 B   |

<!-- -->

***

### Never[​](#never "Direct link to Never")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 47.96 ns     | 0.636 ns   | 0.595 ns   | 360 B     |
| Imposter        | 127.82 ns    | 1.406 ns   | 1.315 ns   | 616 B     |
| Mockolate       | 62.31 ns     | 0.694 ns   | 0.616 ns   | 384 B     |
| Moq             | 23,835.04 ns | 454.672 ns | 486.494 ns | 6999 B    |
| NSubstitute     | 2,884.27 ns  | 45.552 ns  | 40.380 ns  | 7056 B    |
| FakeItEasy      | 2,594.86 ns  | 51.638 ns  | 78.857 ns  | 5105 B    |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 628.89 ns     | 10.696 ns    | 10.505 ns    | 2528 B    |
| Imposter        | 478.43 ns     | 6.348 ns     | 5.627 ns     | 2288 B    |
| Mockolate       | 328.40 ns     | 3.886 ns     | 3.635 ns     | 1376 B    |
| Moq             | 136,898.31 ns | 1,350.411 ns | 1,197.104 ns | 34890 B   |
| NSubstitute     | 8,884.73 ns   | 133.599 ns   | 118.432 ns   | 16801 B   |
| FakeItEasy      | 9,145.61 ns   | 180.506 ns   | 193.140 ns   | 18863 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2027-01-01T02:20:00.380Z*
