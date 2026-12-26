---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-26** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 438.00 ns | 4.538 ns | 3.789 ns | 1512 B |
| Imposter | 261.38 ns | 1.844 ns | 1.635 ns | 1096 B |
| Mockolate | 189.73 ns | 1.565 ns | 1.388 ns | 728 B |
| Moq | 205,797.62 ns | 1,559.459 ns | 1,458.719 ns | 24316 B |
| NSubstitute | 6,884.49 ns | 34.139 ns | 30.264 ns | 10024 B |
| FakeItEasy | 7,027.08 ns | 24.606 ns | 20.547 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 246958
  bar [438, 261.38, 189.73, 205797.62, 6884.49, 7027.08]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 52.01 ns | 0.915 ns | 0.811 ns | 360 B |
| Imposter | 134.84 ns | 1.496 ns | 1.326 ns | 616 B |
| Mockolate | 74.73 ns | 1.465 ns | 1.905 ns | 384 B |
| Moq | 54,029.02 ns | 668.134 ns | 592.284 ns | 6917 B |
| NSubstitute | 3,791.88 ns | 36.321 ns | 33.975 ns | 7056 B |
| FakeItEasy | 3,466.44 ns | 55.553 ns | 51.964 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 64835
  bar [52.01, 134.84, 74.73, 54029.02, 3791.88, 3466.44]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 897.88 ns | 5.812 ns | 5.152 ns | 2528 B |
| Imposter | 561.37 ns | 7.801 ns | 6.915 ns | 2288 B |
| Mockolate | 456.65 ns | 4.030 ns | 3.573 ns | 1376 B |
| Moq | 299,489.97 ns | 2,991.896 ns | 2,798.621 ns | 34890 B |
| NSubstitute | 12,411.41 ns | 109.947 ns | 102.844 ns | 16633 B |
| FakeItEasy | 12,763.12 ns | 133.586 ns | 124.956 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 359388
  bar [897.88, 561.37, 456.65, 299489.97, 12411.41, 12763.12]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-26T02:20:13.965Z*
