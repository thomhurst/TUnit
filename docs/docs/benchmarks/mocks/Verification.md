---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-14** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 540.26 ns | 2.093 ns | 1.856 ns | 1512 B |
| Imposter | 334.09 ns | 3.441 ns | 3.218 ns | 1096 B |
| Mockolate | 245.93 ns | 2.329 ns | 2.064 ns | 728 B |
| Moq | 89,473.77 ns | 459.062 ns | 406.947 ns | 24314 B |
| NSubstitute | 6,924.42 ns | 37.025 ns | 32.821 ns | 10024 B |
| FakeItEasy | 5,762.58 ns | 36.451 ns | 30.438 ns | 10501 B |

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
  y-axis "Time (ns)" 0 --> 107369
  bar [540.26, 334.09, 245.93, 89473.77, 6924.42, 5762.58]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 73.50 ns | 1.078 ns | 1.008 ns | 360 B |
| Imposter | 172.42 ns | 1.649 ns | 1.542 ns | 616 B |
| Mockolate | 95.74 ns | 1.432 ns | 1.339 ns | 384 B |
| Moq | 21,443.38 ns | 200.151 ns | 177.428 ns | 6914 B |
| NSubstitute | 3,531.80 ns | 22.110 ns | 20.682 ns | 7056 B |
| FakeItEasy | 2,845.52 ns | 9.778 ns | 8.668 ns | 5118 B |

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
  y-axis "Time (ns)" 0 --> 25733
  bar [73.5, 172.42, 95.74, 21443.38, 3531.8, 2845.52]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 954.17 ns | 11.508 ns | 10.764 ns | 2528 B |
| Imposter | 683.71 ns | 7.862 ns | 7.354 ns | 2288 B |
| Mockolate | 511.36 ns | 1.947 ns | 1.726 ns | 1376 B |
| Moq | 120,803.52 ns | 962.263 ns | 853.021 ns | 35105 B |
| NSubstitute | 11,872.76 ns | 52.610 ns | 41.075 ns | 16633 B |
| FakeItEasy | 10,252.74 ns | 62.185 ns | 55.125 ns | 18875 B |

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
  y-axis "Time (ns)" 0 --> 144965
  bar [954.17, 683.71, 511.36, 120803.52, 11872.76, 10252.74]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-14T02:24:27.783Z*
