---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-16** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 433.80 ns | 5.622 ns | 5.259 ns | 1512 B |
| Imposter | 270.75 ns | 4.360 ns | 4.078 ns | 1096 B |
| Mockolate | 204.65 ns | 3.869 ns | 3.619 ns | 728 B |
| Moq | 206,147.66 ns | 894.636 ns | 836.843 ns | 24316 B |
| NSubstitute | 6,932.76 ns | 31.365 ns | 29.338 ns | 10024 B |
| FakeItEasy | 7,198.37 ns | 65.905 ns | 61.648 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 247378
  bar [433.8, 270.75, 204.65, 206147.66, 6932.76, 7198.37]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 53.21 ns | 1.046 ns | 1.162 ns | 360 B |
| Imposter | 131.17 ns | 2.103 ns | 1.864 ns | 616 B |
| Mockolate | 69.83 ns | 0.839 ns | 0.744 ns | 384 B |
| Moq | 54,558.15 ns | 590.148 ns | 552.025 ns | 6917 B |
| NSubstitute | 3,779.01 ns | 74.900 ns | 70.061 ns | 7056 B |
| FakeItEasy | 3,520.18 ns | 49.689 ns | 46.479 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 65470
  bar [53.21, 131.17, 69.83, 54558.15, 3779.01, 3520.18]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 815.03 ns | 9.778 ns | 9.146 ns | 2528 B |
| Imposter | 563.51 ns | 6.906 ns | 5.767 ns | 2288 B |
| Mockolate | 464.94 ns | 2.606 ns | 2.438 ns | 1376 B |
| Moq | 303,187.00 ns | 1,757.408 ns | 1,557.897 ns | 35225 B |
| NSubstitute | 13,116.03 ns | 86.600 ns | 81.005 ns | 16745 B |
| FakeItEasy | 12,839.07 ns | 144.559 ns | 135.221 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 363825
  bar [815.03, 563.51, 464.94, 303187, 13116.03, 12839.07]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-16T02:20:13.572Z*
