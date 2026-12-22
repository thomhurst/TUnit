# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-22** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock verification workflows, including creation, setup and invocation where applicable:

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 392.75 ns    | 7.794 ns   | 7.655 ns   | 1512 B    |
| Imposter        | 243.96 ns    | 4.699 ns   | 5.771 ns   | 1096 B    |
| Mockolate       | 186.11 ns    | 2.202 ns   | 2.060 ns   | 728 B     |
| Moq             | 65,553.17 ns | 809.461 ns | 757.170 ns | 24314 B   |
| NSubstitute     | 5,386.87 ns  | 32.048 ns  | 26.762 ns  | 10024 B   |
| FakeItEasy      | 4,457.26 ns  | 68.086 ns  | 56.855 ns  | 10501 B   |

<!-- -->

***

### Never[​](#never "Direct link to Never")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 47.74 ns     | 0.939 ns   | 1.118 ns   | 360 B     |
| Imposter        | 119.91 ns    | 2.391 ns   | 3.722 ns   | 616 B     |
| Mockolate       | 61.27 ns     | 1.055 ns   | 0.987 ns   | 384 B     |
| Moq             | 15,517.25 ns | 136.676 ns | 127.846 ns | 6914 B    |
| NSubstitute     | 2,875.74 ns  | 27.570 ns  | 25.789 ns  | 7056 B    |
| FakeItEasy      | 2,234.45 ns  | 16.946 ns  | 14.151 ns  | 5118 B    |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean         | Error      | StdDev     | Allocated |
| --------------- | ------------ | ---------- | ---------- | --------- |
| **TUnit.Mocks** | 710.99 ns    | 7.988 ns   | 7.472 ns   | 2528 B    |
| Imposter        | 493.04 ns    | 9.835 ns   | 11.326 ns  | 2288 B    |
| Mockolate       | 354.68 ns    | 6.951 ns   | 10.404 ns  | 1376 B    |
| Moq             | 88,589.76 ns | 810.348 ns | 758.000 ns | 34882 B   |
| NSubstitute     | 8,975.91 ns  | 125.169 ns | 117.084 ns | 16633 B   |
| FakeItEasy      | 8,022.76 ns  | 144.596 ns | 135.255 ns | 18716 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-22T02:21:23.867Z*
