#if !GHOST_UNITTEST

using BenchmarkDotNet.Running;
using Ghost.UnitTest.Benchmarks;

namespace Ghost.UnitTest;

public class Program
{
    private static void Main(string[] args)
    {
        if (args.Length > 0)
        {
            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
            return;
        }

        BenchmarkRunner.Run<EntitiesBenchmark>();
    }
}

#endif