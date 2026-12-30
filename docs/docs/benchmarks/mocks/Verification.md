---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 395.06 ns | 6.562 ns | 6.138 ns | 1512 B |
| Imposter | 245.24 ns | 3.771 ns | 3.527 ns | 1096 B |
| Mockolate | 176.47 ns | 3.216 ns | 3.008 ns | 728 B |
| Moq | 67,767.16 ns | 1,298.111 ns | 1,494.907 ns | 24314 B |
| NSubstitute | 5,442.75 ns | 42.302 ns | 39.569 ns | 10024 B |
| FakeItEasy | 4,346.92 ns | 59.002 ns | 55.191 ns | 10501 B |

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
  y-axis "Time (ns)" 0 --> 81321
  bar [395.06, 245.24, 176.47, 67767.16, 5442.75, 4346.92]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 50.81 ns | 0.998 ns | 0.933 ns | 360 B |
| Imposter | 130.36 ns | 2.589 ns | 2.771 ns | 616 B |
| Mockolate | 73.87 ns | 1.239 ns | 1.566 ns | 384 B |
| Moq | 16,948.41 ns | 178.223 ns | 166.710 ns | 6914 B |
| NSubstitute | 2,816.62 ns | 19.372 ns | 18.120 ns | 7056 B |
| FakeItEasy | 2,293.16 ns | 11.113 ns | 9.280 ns | 5118 B |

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
  y-axis "Time (ns)" 0 --> 20339
  bar [50.81, 130.36, 73.87, 16948.41, 2816.62, 2293.16]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 719.37 ns | 8.870 ns | 8.297 ns | 2528 B |
| Imposter | 498.62 ns | 9.722 ns | 9.983 ns | 2288 B |
| Mockolate | 374.70 ns | 4.672 ns | 4.370 ns | 1376 B |
| Moq | 88,017.90 ns | 574.429 ns | 479.674 ns | 34882 B |
| NSubstitute | 8,514.79 ns | 104.667 ns | 97.905 ns | 16633 B |
| FakeItEasy | 7,375.42 ns | 137.932 ns | 122.273 ns | 18716 B |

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
  y-axis "Time (ns)" 0 --> 105622
  bar [719.37, 498.62, 374.7, 88017.9, 8514.79, 7375.42]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-30T02:19:23.348Z*
