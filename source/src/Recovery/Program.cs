using MultiTunnelDL.Core;

return args.Length == 0 ? await RecoveryWorker.Run(Console.In, Console.Out, CancellationToken.None) : 1;
