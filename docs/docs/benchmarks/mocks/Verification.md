---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-13** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 297.53 ns | 5.901 ns | 5.795 ns | 1512 B |
| Imposter | 183.29 ns | 2.950 ns | 2.760 ns | 1096 B |
| Mockolate | 127.78 ns | 2.364 ns | 3.539 ns | 728 B |
| Moq | 51,427.83 ns | 1,025.016 ns | 1,220.208 ns | 24328 B |
| NSubstitute | 3,851.87 ns | 73.149 ns | 64.845 ns | 10024 B |
| FakeItEasy | 3,870.43 ns | 64.049 ns | 59.911 ns | 10506 B |

```mermaid
%%{init: {
  'theme':'base',
  'themeVariables': {
    'primaryColor': '#2563eb',
    'primaryTextColor': '#1f2937',
    'primaryBorderColor': '#1e40af',
    'lineColor': '#6b7280',
    'secondaryColor': '#7c3aed',
    'tertiaryColor': '#dc2626',
    'background': '#ffffff',
    'pie1': '#2563eb',
    'pie2': '#7c3aed',
    'pie3': '#dc2626',
    'pie4': '#f59e0b',
    'pie5': '#10b981',
    'pie6': '#06b6d4',
    'pie7': '#ec4899',
    'pie8': '#6366f1'
  }
}}%%
xychart-beta
  title "Verification Performance Comparison"
  x-axis ["TUnit.Mocks", "Imposter", "Mockolate", "Moq", "NSubstitute", "FakeItEasy"]
  y-axis "Time (ns)" 0 --> 61714
  bar [297.53, 183.29, 127.78, 51427.83, 3851.87, 3870.43]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 34.53 ns | 0.682 ns | 0.785 ns | 360 B |
| Imposter | 90.61 ns | 1.800 ns | 2.276 ns | 616 B |
| Mockolate | 44.77 ns | 0.757 ns | 0.591 ns | 384 B |
| Moq | 14,138.14 ns | 269.990 ns | 581.181 ns | 6920 B |
| NSubstitute | 2,216.58 ns | 33.448 ns | 27.931 ns | 7056 B |
| FakeItEasy | 1,994.78 ns | 20.983 ns | 17.522 ns | 5105 B |

```mermaid
%%{init: {
  'theme':'base',
  'themeVariables': {
    'primaryColor': '#2563eb',
    'primaryTextColor': '#1f2937',
    'primaryBorderColor': '#1e40af',
    'lineColor': '#6b7280',
    'secondaryColor': '#7c3aed',
    'tertiaryColor': '#dc2626',
    'background': '#ffffff',
    'pie1': '#2563eb',
    'pie2': '#7c3aed',
    'pie3': '#dc2626',
    'pie4': '#f59e0b',
    'pie5': '#10b981',
    'pie6': '#06b6d4',
    'pie7': '#ec4899',
    'pie8': '#6366f1'
  }
}}%%
xychart-beta
  title "Verification (Never) Performance Comparison"
  x-axis ["TUnit.Mocks", "Imposter", "Mockolate", "Moq", "NSubstitute", "FakeItEasy"]
  y-axis "Time (ns)" 0 --> 16966
  bar [34.53, 90.61, 44.77, 14138.14, 2216.58, 1994.78]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 547.06 ns | 9.272 ns | 9.106 ns | 2528 B |
| Imposter | 372.92 ns | 7.252 ns | 11.075 ns | 2288 B |
| Mockolate | 242.60 ns | 4.774 ns | 4.688 ns | 1376 B |
| Moq | 64,179.94 ns | 1,189.812 ns | 1,706.393 ns | 34897 B |
| NSubstitute | 6,466.48 ns | 90.767 ns | 80.462 ns | 16633 B |
| FakeItEasy | 6,614.19 ns | 125.442 ns | 128.820 ns | 18783 B |

```mermaid
%%{init: {
  'theme':'base',
  'themeVariables': {
    'primaryColor': '#2563eb',
    'primaryTextColor': '#1f2937',
    'primaryBorderColor': '#1e40af',
    'lineColor': '#6b7280',
    'secondaryColor': '#7c3aed',
    'tertiaryColor': '#dc2626',
    'background': '#ffffff',
    'pie1': '#2563eb',
    'pie2': '#7c3aed',
    'pie3': '#dc2626',
    'pie4': '#f59e0b',
    'pie5': '#10b981',
    'pie6': '#06b6d4',
    'pie7': '#ec4899',
    'pie8': '#6366f1'
  }
}}%%
xychart-beta
  title "Verification (Multiple) Performance Comparison"
  x-axis ["TUnit.Mocks", "Imposter", "Mockolate", "Moq", "NSubstitute", "FakeItEasy"]
  y-axis "Time (ns)" 0 --> 77016
  bar [547.06, 372.92, 242.6, 64179.94, 6466.48, 6614.19]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-13T02:24:24.628Z*
