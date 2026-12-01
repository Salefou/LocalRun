// A .NET tool: pack plans it, up runs it only when named in --only
Console.WriteLine(LrEdge.ToolLib.Greeting.For(args.Length > 0 ? args[0] : "tool"));
