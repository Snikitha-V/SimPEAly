using System;

namespace SimPEAly
{
    /// <summary>
    /// Holds current MTP (Module Type Package) loading state & metadata for analytics.
    /// Thread-safe via simple lock since mutation frequency is low (uploads) vs reads.
    /// </summary>
    public sealed class MtpState
    {
        private readonly object _sync = new();

        public bool MtpLoaded { get; private set; }
        public string? FileName { get; private set; }
        public DateTime? UploadedAt { get; private set; }

        public void SetLoaded(string? fileName)
        {
            lock (_sync)
            {
                MtpLoaded = true;
                FileName = fileName;
                UploadedAt = DateTime.UtcNow;
            }
        }

        public void Reset()
        {
            lock (_sync)
            {
                MtpLoaded = false;
                FileName = null;
                UploadedAt = null;
            }
        }
    }
}
