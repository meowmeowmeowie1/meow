namespace SimCallouts
{
    // How the game plugin reaches the ACT plugin: one line per UDP packet, this computer only.
    public static class Wire
    {
        public const int Port = 17734;

        // First thing in every packet, so nothing else on the port is mistaken for a line.
        public const string Prefix = "SimCallouts1|";
    }
}
