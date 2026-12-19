---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-19** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 353.78 ns | 7.011 ns | 11.905 ns | 1512 B |
| Imposter | 211.62 ns | 4.161 ns | 7.396 ns | 1096 B |
| Mockolate | 144.45 ns | 2.837 ns | 3.035 ns | 728 B |
| Moq | 53,981.39 ns | 993.406 ns | 1,144.007 ns | 24328 B |
| NSubstitute | 4,151.93 ns | 71.259 ns | 66.656 ns | 10024 B |
| FakeItEasy | 4,133.00 ns | 79.115 ns | 94.181 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 64778
  bar [353.78, 211.62, 144.45, 53981.39, 4151.93, 4133]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 39.54 ns | 0.780 ns | 1.068 ns | 360 B |
| Imposter | 105.11 ns | 2.077 ns | 3.744 ns | 616 B |
| Mockolate | 51.28 ns | 1.007 ns | 1.987 ns | 384 B |
| Moq | 15,615.83 ns | 307.831 ns | 682.133 ns | 6920 B |
| NSubstitute | 2,310.60 ns | 40.173 ns | 58.885 ns | 7056 B |
| FakeItEasy | 2,008.74 ns | 38.000 ns | 79.321 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 18739
  bar [39.54, 105.11, 51.28, 15615.83, 2310.6, 2008.74]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 544.77 ns | 10.630 ns | 12.242 ns | 2528 B |
| Imposter | 399.29 ns | 7.860 ns | 9.652 ns | 2288 B |
| Mockolate | 268.30 ns | 2.855 ns | 2.384 ns | 1376 B |
| Moq | 73,048.46 ns | 1,324.503 ns | 2,062.092 ns | 34897 B |
| NSubstitute | 7,640.63 ns | 149.032 ns | 193.784 ns | 16633 B |
| FakeItEasy | 7,581.59 ns | 145.903 ns | 162.171 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 87659
  bar [544.77, 399.29, 268.3, 73048.46, 7640.63, 7581.59]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-19T02:23:47.089Z*
