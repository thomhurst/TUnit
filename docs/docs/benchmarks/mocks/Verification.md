---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-29** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 317.32 ns | 3.219 ns | 3.011 ns | 1512 B |
| Imposter | 226.54 ns | 2.604 ns | 2.435 ns | 1096 B |
| Mockolate | 155.30 ns | 0.918 ns | 0.814 ns | 728 B |
| Moq | 94,065.35 ns | 1,170.993 ns | 1,038.055 ns | 24651 B |
| NSubstitute | 5,062.72 ns | 97.250 ns | 111.993 ns | 10024 B |
| FakeItEasy | 4,823.47 ns | 94.242 ns | 157.458 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 112879
  bar [317.32, 226.54, 155.3, 94065.35, 5062.72, 4823.47]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 46.84 ns | 0.587 ns | 0.521 ns | 360 B |
| Imposter | 113.33 ns | 1.059 ns | 0.827 ns | 616 B |
| Mockolate | 57.69 ns | 0.221 ns | 0.206 ns | 384 B |
| Moq | 22,452.80 ns | 390.649 ns | 365.413 ns | 6919 B |
| NSubstitute | 2,784.75 ns | 19.730 ns | 17.490 ns | 7056 B |
| FakeItEasy | 2,416.30 ns | 13.474 ns | 12.604 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 26944
  bar [46.84, 113.33, 57.69, 22452.8, 2784.75, 2416.3]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 601.97 ns | 7.135 ns | 6.674 ns | 2528 B |
| Imposter | 474.35 ns | 7.247 ns | 6.425 ns | 2288 B |
| Mockolate | 323.65 ns | 4.300 ns | 4.022 ns | 1376 B |
| Moq | 138,785.22 ns | 2,109.707 ns | 1,973.421 ns | 34890 B |
| NSubstitute | 8,965.49 ns | 172.777 ns | 184.869 ns | 16633 B |
| FakeItEasy | 8,762.66 ns | 87.449 ns | 81.800 ns | 18815 B |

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
  y-axis "Time (ns)" 0 --> 166543
  bar [601.97, 474.35, 323.65, 138785.22, 8965.49, 8762.66]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-29T02:26:01.462Z*
