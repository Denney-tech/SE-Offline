namespace SEOffline
{
    public static class Program
    {
        // the commands stand in another class: the JIT meets the game's types only once Headless has made them loadable
        public static int Main(string[] args) => Headless.Run(() => Cli.Run(args));
    }
}
