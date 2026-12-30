using System;
using System.Runtime.InteropServices;

[assembly: TypeMap<Group>("catch", typeof(HandlerTarget), typeof(OnlyInHandler))]
[assembly: TypeMap<Group>("other", typeof(UnusedTarget), typeof(UnusedCondition))]
[assembly: TypeMapAssociation<Group>(typeof(OnlyInHandler), typeof(UnusedTarget))]

// Direct, closed group requests also work with the NativeAOT scanner.
// Do not refer to the exception type outside the catch clause.
try
{
    var map = TypeMapping.GetOrCreateExternalTypeMapping<Group>();
    if (!map.TryGetValue("catch", out var target) || target != typeof(HandlerTarget))
        return 1;
    var proxies = TypeMapping.GetOrCreateProxyTypeMapping<Group>();
    if (proxies.TryGetValue(target, out _))
        return 2;
    Console.WriteLine("PASS catch-only external map");
    return 0;
}
catch (OnlyInHandler)
{
    return 3;
}

sealed class Group;
sealed class HandlerTarget;
sealed class UnusedTarget;
sealed class OnlyInHandler : Exception;
sealed class UnusedCondition;
