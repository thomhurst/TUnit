# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-04** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock verification workflows, including creation, setup and invocation where applicable:

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 472.55 ns     | 6.703 ns     | 5.942 ns     | 1512 B    |
| Imposter        | 281.27 ns     | 3.329 ns     | 2.780 ns     | 1096 B    |
| Mockolate       | 207.69 ns     | 2.324 ns     | 2.174 ns     | 712 B     |
| Moq             | 372,489.70 ns | 2,160.284 ns | 1,915.035 ns | 24300 B   |
| NSubstitute     | 6,719.73 ns   | 17.840 ns    | 14.897 ns    | 10024 B   |
| FakeItEasy      | 6,961.62 ns   | 83.451 ns    | 78.060 ns    | 10506 B   |

<!-- -->

***

### Never[​](#never "Direct link to Never")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 50.74 ns     | 1.004 ns   | 1.959 ns   | 360 B     |
| Imposter        | 124.30 ns    | 0.908 ns   | 0.805 ns   | 616 B     |
| Mockolate       | 65.65 ns     | 1.291 ns   | 1.208 ns   | 368 B     |
| Moq             | 94,121.95 ns | 688.484 ns | 644.008 ns | 6917 B    |
| NSubstitute     | 3,889.74 ns  | 42.277 ns  | 37.478 ns  | 7056 B    |
| FakeItEasy      | 3,418.49 ns  | 26.340 ns  | 23.349 ns  | 5105 B    |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean          | Error        | StdDev       | Allocated |
| --------------- | ------------- | ------------ | ------------ | --------- |
| **TUnit.Mocks** | 801.03 ns     | 11.001 ns    | 10.290 ns    | 2528 B    |
| Imposter        | 547.29 ns     | 9.496 ns     | 8.882 ns     | 2288 B    |
| Mockolate       | 424.96 ns     | 8.332 ns     | 7.794 ns     | 1360 B    |
| Moq             | 508,638.40 ns | 2,922.900 ns | 2,734.082 ns | 34890 B   |
| NSubstitute     | 12,301.51 ns  | 105.668 ns   | 93.672 ns    | 16745 B   |
| FakeItEasy      | 13,320.64 ns  | 178.219 ns   | 166.706 ns   | 18815 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-04T02:23:58.320Z*
