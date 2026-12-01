---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-01** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 307.76 ns | 6.132 ns | 14.090 ns | 1512 B |
| Imposter | 190.33 ns | 3.784 ns | 5.664 ns | 1096 B |
| Mockolate | 131.67 ns | 2.026 ns | 1.990 ns | 712 B |
| Moq | 111,671.04 ns | 1,734.757 ns | 1,622.692 ns | 24553 B |
| NSubstitute | 3,698.39 ns | 72.467 ns | 71.173 ns | 10024 B |
| FakeItEasy | 3,923.09 ns | 45.957 ns | 38.376 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 134006
  bar [307.76, 190.33, 131.67, 111671.04, 3698.39, 3923.09]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 36.59 ns | 0.730 ns | 1.883 ns | 360 B |
| Imposter | 93.66 ns | 1.744 ns | 1.362 ns | 616 B |
| Mockolate | 50.28 ns | 0.770 ns | 0.720 ns | 368 B |
| Moq | 29,395.50 ns | 220.576 ns | 184.191 ns | 6919 B |
| NSubstitute | 2,191.10 ns | 30.719 ns | 28.734 ns | 7056 B |
| FakeItEasy | 2,006.93 ns | 23.874 ns | 22.332 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 35275
  bar [36.59, 93.66, 50.28, 29395.5, 2191.1, 2006.93]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 556.47 ns | 10.987 ns | 10.277 ns | 2528 B |
| Imposter | 352.02 ns | 6.972 ns | 7.750 ns | 2288 B |
| Mockolate | 258.04 ns | 5.112 ns | 7.494 ns | 1360 B |
| Moq | 153,073.60 ns | 1,603.133 ns | 1,421.136 ns | 34969 B |
| NSubstitute | 7,070.98 ns | 58.463 ns | 48.819 ns | 16745 B |
| FakeItEasy | 7,029.90 ns | 63.187 ns | 56.013 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 183689
  bar [556.47, 352.02, 258.04, 153073.6, 7070.98, 7029.9]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-01T02:25:53.443Z*
