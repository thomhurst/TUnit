---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-18** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 433.55 ns | 8.563 ns | 14.069 ns | 1512 B |
| Imposter | 305.33 ns | 6.011 ns | 9.359 ns | 1096 B |
| Mockolate | 206.89 ns | 4.065 ns | 5.829 ns | 728 B |
| Moq | 121,905.28 ns | 2,399.264 ns | 3,034.302 ns | 24324 B |
| NSubstitute | 6,820.40 ns | 133.890 ns | 131.498 ns | 10024 B |
| FakeItEasy | 6,697.49 ns | 87.280 ns | 72.883 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 146287
  bar [433.55, 305.33, 206.89, 121905.28, 6820.4, 6697.49]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 65.98 ns | 1.313 ns | 1.562 ns | 360 B |
| Imposter | 158.83 ns | 0.545 ns | 0.484 ns | 616 B |
| Mockolate | 80.71 ns | 0.421 ns | 0.393 ns | 384 B |
| Moq | 30,361.62 ns | 594.102 ns | 729.611 ns | 6919 B |
| NSubstitute | 3,889.87 ns | 25.136 ns | 19.625 ns | 7056 B |
| FakeItEasy | 3,487.79 ns | 13.243 ns | 11.058 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 36434
  bar [65.98, 158.83, 80.71, 30361.62, 3889.87, 3487.79]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 842.46 ns | 5.408 ns | 4.794 ns | 2528 B |
| Imposter | 654.76 ns | 5.059 ns | 4.732 ns | 2288 B |
| Mockolate | 446.45 ns | 3.120 ns | 2.918 ns | 1376 B |
| Moq | 188,802.30 ns | 1,676.829 ns | 1,486.466 ns | 34890 B |
| NSubstitute | 12,082.16 ns | 44.889 ns | 35.047 ns | 16801 B |
| FakeItEasy | 10,939.79 ns | 121.219 ns | 107.458 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 226563
  bar [842.46, 654.76, 446.45, 188802.3, 12082.16, 10939.79]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-18T02:21:10.858Z*
