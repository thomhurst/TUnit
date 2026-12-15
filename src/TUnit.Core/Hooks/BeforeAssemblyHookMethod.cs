namespace TUnit.Core.Hooks;

public record BeforeAssemblyHookMethod : StaticHookMethod<AssemblyHookContext>
{
    public override ValueTask ExecuteAsync(AssemblyHookContext context, CancellationToken cancellationToken)
    {
        return HookExecutor.ExecuteBeforeAssemblyHook(MethodInfo, context,
            () => InvokeBodyAsync(context, cancellationToken), cancellationToken
        );
    }
}
