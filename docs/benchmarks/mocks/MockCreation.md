# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-27** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 30.59 ns    | 1.272 ns  | 3.751 ns  | 216 B     |
| Imposter        | 73.61 ns    | 1.438 ns  | 2.015 ns  | 360 B     |
| Mockolate       | 15.70 ns    | 0.313 ns  | 0.478 ns  | 136 B     |
| Moq             | 844.55 ns   | 10.735 ns | 10.041 ns | 2040 B    |
| NSubstitute     | 1,447.97 ns | 14.597 ns | 13.654 ns | 4984 B    |
| FakeItEasy      | 1,034.02 ns | 20.382 ns | 23.472 ns | 2701 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 34.34 ns    | 0.676 ns  | 1.454 ns  | 216 B     |
| Imposter        | 123.56 ns   | 1.542 ns  | 1.442 ns  | 568 B     |
| Mockolate       | 17.12 ns    | 0.516 ns  | 1.520 ns  | 136 B     |
| Moq             | 801.65 ns   | 14.154 ns | 13.240 ns | 1904 B    |
| NSubstitute     | 1,364.89 ns | 27.259 ns | 53.806 ns | 4984 B    |
| FakeItEasy      | 1,040.95 ns | 15.756 ns | 14.739 ns | 2701 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-27T02:20:40.935Z*
