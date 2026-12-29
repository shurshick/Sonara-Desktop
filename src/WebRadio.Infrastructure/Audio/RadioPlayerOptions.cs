namespace WebRadio.Infrastructure.Audio
{
    public sealed class RadioPlayerOptions
    {
        public int NetworkCachingMilliseconds { get; set; } = 1500;
        public int InitialVolume { get; set; } = 70;
    }
}
