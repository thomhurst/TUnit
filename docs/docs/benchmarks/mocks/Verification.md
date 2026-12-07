---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-07** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 424.55 ns | 3.968 ns | 3.517 ns | 1512 B |
| Imposter | 255.60 ns | 2.268 ns | 1.894 ns | 1096 B |
| Mockolate | 193.02 ns | 3.193 ns | 2.986 ns | 728 B |
| Moq | 372,714.93 ns | 1,678.139 ns | 1,487.626 ns | 24554 B |
| NSubstitute | 6,722.30 ns | 40.265 ns | 35.694 ns | 10024 B |
| FakeItEasy | 7,001.58 ns | 66.189 ns | 61.913 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 447258
  bar [424.55, 255.6, 193.02, 372714.93, 6722.3, 7001.58]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 51.87 ns | 0.563 ns | 0.499 ns | 360 B |
| Imposter | 129.25 ns | 1.616 ns | 1.433 ns | 616 B |
| Mockolate | 69.73 ns | 1.326 ns | 1.107 ns | 384 B |
| Moq | 95,205.17 ns | 674.766 ns | 631.176 ns | 7029 B |
| NSubstitute | 3,710.36 ns | 21.765 ns | 20.359 ns | 7056 B |
| FakeItEasy | 3,472.17 ns | 41.917 ns | 39.209 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 114247
  bar [51.87, 129.25, 69.73, 95205.17, 3710.36, 3472.17]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 819.80 ns | 12.875 ns | 12.043 ns | 2528 B |
| Imposter | 560.52 ns | 9.248 ns | 8.651 ns | 2288 B |
| Mockolate | 447.63 ns | 6.066 ns | 5.674 ns | 1376 B |
| Moq | 507,336.51 ns | 4,447.818 ns | 3,942.875 ns | 35114 B |
| NSubstitute | 12,554.94 ns | 131.544 ns | 123.046 ns | 16633 B |
| FakeItEasy | 12,861.98 ns | 112.121 ns | 99.393 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 608804
  bar [819.8, 560.52, 447.63, 507336.51, 12554.94, 12861.98]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-07T02:22:06.601Z*
