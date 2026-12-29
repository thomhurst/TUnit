### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
TUnit0061 | Usage | Error | ClassDataSource type requires parameterless constructor
TUnit0062 | Usage | Warning | CancellationToken must be the last parameter
TUnit0073 | Usage | Error | Missing polyfill types required by TUnit
TUnit0074 | Usage | Error | Hook attribute is redundant on an override
TUnit0075 | Usage | Warning | Use the hook cancellation token for setup
TUnit0076 | Usage | Error | Data source Arguments fit more than one overload equally well
TUnit0077 | Usage | Error | Span params parameters are not supported on tests
TUnit0078 | Usage | Warning | Invalid Impact link
TUnit0079 | Usage | Warning | Eager has no effect on a class data source that is not shared

### Removed Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
TUnit0015 | Usage | Error | Changed to Warning severity (CancellationToken parameter now optional)
TUnit0032 | Usage | Error | Removed - runtime exclusion via NotInParallelLock makes [DependsOn] + [NotInParallel] safe to combine
TUnit0043 | Usage | Error | Changed to Info severity (now a suggestion instead of error)
TUnit0300 | Usage | Warning | Removed - rule was inaccurate and produced false positives
TUnit0301 | Usage | Warning | Removed - rule was inaccurate and produced false positives
TUnit0302 | Usage | Warning | Removed - rule was never implemented and the underlying claim was inaccurate
