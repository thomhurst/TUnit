---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-12** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 343.86 ns | 5.392 ns | 5.044 ns | 1512 B |
| Imposter | 237.02 ns | 1.895 ns | 1.582 ns | 1096 B |
| Mockolate | 152.64 ns | 1.902 ns | 1.686 ns | 728 B |
| Moq | 94,778.87 ns | 566.326 ns | 472.908 ns | 24324 B |
| NSubstitute | 5,341.69 ns | 57.896 ns | 54.156 ns | 10024 B |
| FakeItEasy | 5,371.20 ns | 63.845 ns | 59.721 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 113735
  bar [343.86, 237.02, 152.64, 94778.87, 5341.69, 5371.2]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 45.31 ns | 0.374 ns | 0.350 ns | 360 B |
| Imposter | 144.21 ns | 2.078 ns | 1.735 ns | 616 B |
| Mockolate | 59.81 ns | 0.431 ns | 0.403 ns | 384 B |
| Moq | 23,714.76 ns | 342.347 ns | 320.231 ns | 6919 B |
| NSubstitute | 3,069.22 ns | 13.718 ns | 12.161 ns | 7056 B |
| FakeItEasy | 2,837.57 ns | 27.927 ns | 24.756 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 28458
  bar [45.31, 144.21, 59.81, 23714.76, 3069.22, 2837.57]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 671.41 ns | 10.658 ns | 9.970 ns | 2528 B |
| Imposter | 517.93 ns | 7.343 ns | 6.869 ns | 2288 B |
| Mockolate | 339.86 ns | 3.125 ns | 2.923 ns | 1376 B |
| Moq | 138,944.62 ns | 1,951.326 ns | 1,825.272 ns | 34890 B |
| NSubstitute | 9,489.03 ns | 80.436 ns | 75.240 ns | 16633 B |
| FakeItEasy | 9,489.25 ns | 144.639 ns | 120.780 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 166734
  bar [671.41, 517.93, 339.86, 138944.62, 9489.03, 9489.25]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-12T02:21:56.578Z*
