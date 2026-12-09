---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-09** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 356.06 ns | 2.591 ns | 2.424 ns | 1512 B |
| Imposter | 218.14 ns | 1.662 ns | 1.388 ns | 1096 B |
| Mockolate | 176.38 ns | 2.428 ns | 2.271 ns | 728 B |
| Moq | 64,945.51 ns | 452.085 ns | 400.761 ns | 24314 B |
| NSubstitute | 5,203.61 ns | 103.011 ns | 110.220 ns | 10024 B |
| FakeItEasy | 4,116.51 ns | 70.925 ns | 62.874 ns | 10501 B |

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
  y-axis "Time (ns)" 0 --> 77935
  bar [356.06, 218.14, 176.38, 64945.51, 5203.61, 4116.51]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 45.04 ns | 0.500 ns | 0.444 ns | 360 B |
| Imposter | 110.71 ns | 1.316 ns | 1.231 ns | 616 B |
| Mockolate | 60.23 ns | 0.883 ns | 0.783 ns | 384 B |
| Moq | 15,059.87 ns | 100.648 ns | 94.146 ns | 6914 B |
| NSubstitute | 2,416.16 ns | 14.501 ns | 12.855 ns | 7056 B |
| FakeItEasy | 1,918.72 ns | 8.557 ns | 7.586 ns | 5118 B |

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
  y-axis "Time (ns)" 0 --> 18072
  bar [45.04, 110.71, 60.23, 15059.87, 2416.16, 1918.72]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 644.90 ns | 7.086 ns | 6.628 ns | 2528 B |
| Imposter | 457.54 ns | 6.678 ns | 6.246 ns | 2288 B |
| Mockolate | 353.88 ns | 2.002 ns | 1.563 ns | 1376 B |
| Moq | 86,055.97 ns | 800.206 ns | 668.208 ns | 35329 B |
| NSubstitute | 8,273.06 ns | 87.208 ns | 81.575 ns | 16745 B |
| FakeItEasy | 7,141.49 ns | 75.710 ns | 59.110 ns | 18716 B |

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
  y-axis "Time (ns)" 0 --> 103268
  bar [644.9, 457.54, 353.88, 86055.97, 8273.06, 7141.49]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-09T02:28:32.293Z*
