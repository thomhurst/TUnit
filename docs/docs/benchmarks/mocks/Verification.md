---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-27** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 383.34 ns | 6.894 ns | 5.382 ns | 1512 B |
| Imposter | 221.98 ns | 4.246 ns | 6.355 ns | 1096 B |
| Mockolate | 165.27 ns | 1.897 ns | 1.584 ns | 728 B |
| Moq | 63,819.04 ns | 1,262.956 ns | 1,454.422 ns | 24314 B |
| NSubstitute | 4,878.96 ns | 46.433 ns | 38.774 ns | 10024 B |
| FakeItEasy | 3,988.19 ns | 36.618 ns | 30.578 ns | 10501 B |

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
  y-axis "Time (ns)" 0 --> 76583
  bar [383.34, 221.98, 165.27, 63819.04, 4878.96, 3988.19]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 43.57 ns | 0.608 ns | 0.539 ns | 360 B |
| Imposter | 114.56 ns | 1.388 ns | 1.231 ns | 616 B |
| Mockolate | 61.84 ns | 1.176 ns | 1.308 ns | 384 B |
| Moq | 15,428.89 ns | 83.946 ns | 78.523 ns | 6914 B |
| NSubstitute | 2,482.26 ns | 49.196 ns | 43.611 ns | 7056 B |
| FakeItEasy | 2,016.53 ns | 40.081 ns | 41.160 ns | 5118 B |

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
  y-axis "Time (ns)" 0 --> 18515
  bar [43.57, 114.56, 61.84, 15428.89, 2482.26, 2016.53]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 698.64 ns | 12.454 ns | 12.231 ns | 2528 B |
| Imposter | 482.46 ns | 9.645 ns | 19.703 ns | 2288 B |
| Mockolate | 371.87 ns | 7.036 ns | 7.528 ns | 1376 B |
| Moq | 88,489.52 ns | 850.821 ns | 795.858 ns | 34882 B |
| NSubstitute | 8,736.05 ns | 166.770 ns | 163.790 ns | 16633 B |
| FakeItEasy | 7,725.63 ns | 153.386 ns | 309.848 ns | 18715 B |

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
  y-axis "Time (ns)" 0 --> 106188
  bar [698.64, 482.46, 371.87, 88489.52, 8736.05, 7725.63]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-27T02:20:40.935Z*
