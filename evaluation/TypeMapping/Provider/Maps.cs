using System.Runtime.InteropServices;
using Fixtures;

[assembly: TypeMap<Family<int>.Group>("Case", typeof(Family<Left.Same>.Nested<byte[]>))]
[assembly: TypeMap<Family<int>.Group>("case", typeof(Left.Same), typeof(Right.Same[,]))]
[assembly: TypeMapAssociation<Family<int>.Group>(typeof(Left.Same), typeof(Right.Same))]
[assembly: TypeMapAssociation<Family<int>.Group>(typeof(Family<Left.Same>), typeof(Right.Same))]
[assembly: TypeMapAssociation<Family<int>.Group>(typeof(Family<Right.Same>), typeof(Left.Same))]
[assembly: TypeMapAssociation<Family<int>.Group>(typeof(Family<Shared.Duplicate>), typeof(Right.Same))]
[assembly: TypeMap<Family<string>.Group>("Case", typeof(Left.Same))]
[assembly: TypeMap<Hidden>("unrelated", typeof(Right.Same))]
[assembly: TypeMap<Loop>("once", typeof(Right.Same))]
[assembly: TypeMapAssemblyTarget<Loop>("TypeMapping")]
[assembly: TypeMap<BadExternal>("duplicate", typeof(Right.Same))]

namespace Fixtures
{
    public class Family<T>
    {
        public class Group;
        public class Nested<U>;
    }

    public class Hidden;
    public class Loop;
    public class BadExternal;
    public static class Exports
    {
        [UnmanagedCallersOnly(EntryPoint = "provider_export")] public static int Named() => 1;
        [UnmanagedCallersOnly] public static int Callback() => 2;
    }
}

namespace Left { public class Same; }
namespace Right { public class Same; }
namespace Shared { internal class Duplicate; }
