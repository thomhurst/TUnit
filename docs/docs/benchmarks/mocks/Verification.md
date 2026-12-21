---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-21** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 550.04 ns | 6.271 ns | 5.559 ns | 1512 B |
| Imposter | 343.54 ns | 2.332 ns | 2.181 ns | 1096 B |
| Mockolate | 240.21 ns | 3.030 ns | 2.834 ns | 728 B |
| Moq | 87,556.44 ns | 729.668 ns | 646.832 ns | 24314 B |
| NSubstitute | 7,047.27 ns | 24.806 ns | 20.714 ns | 10024 B |
| FakeItEasy | 5,707.45 ns | 33.346 ns | 29.561 ns | 10501 B |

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
  y-axis "Time (ns)" 0 --> 105068
  bar [550.04, 343.54, 240.21, 87556.44, 7047.27, 5707.45]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 64.79 ns | 1.296 ns | 2.617 ns | 360 B |
| Imposter | 171.43 ns | 3.356 ns | 3.296 ns | 616 B |
| Mockolate | 88.59 ns | 1.688 ns | 4.205 ns | 384 B |
| Moq | 21,379.22 ns | 336.978 ns | 298.722 ns | 6914 B |
| NSubstitute | 3,460.54 ns | 28.890 ns | 27.024 ns | 7056 B |
| FakeItEasy | 2,810.86 ns | 19.728 ns | 17.489 ns | 5118 B |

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
  y-axis "Time (ns)" 0 --> 25656
  bar [64.79, 171.43, 88.59, 21379.22, 3460.54, 2810.86]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 903.11 ns | 14.200 ns | 13.283 ns | 2528 B |
| Imposter | 663.55 ns | 10.197 ns | 9.539 ns | 2288 B |
| Mockolate | 495.51 ns | 2.966 ns | 2.630 ns | 1376 B |
| Moq | 119,834.62 ns | 1,071.316 ns | 1,002.110 ns | 34882 B |
| NSubstitute | 11,824.61 ns | 95.772 ns | 89.585 ns | 16633 B |
| FakeItEasy | 10,217.57 ns | 135.831 ns | 120.411 ns | 18715 B |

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
  y-axis "Time (ns)" 0 --> 143802
  bar [903.11, 663.55, 495.51, 119834.62, 11824.61, 10217.57]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-21T02:21:43.398Z*
