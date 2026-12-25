if (args.Length > 1 && args[0] == "job") return Knockdown.JobTest.Run(args[1]);
return Knockdown.Bench.Run(args.Contains("town"));
