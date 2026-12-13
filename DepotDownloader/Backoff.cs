// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.Threading;
using System.Threading.Tasks;

namespace DepotDownloader
{
    sealed class Backoff
    {
        private int attempts;

        public void RecordAttempt()
        {
            if (attempts < 20)
            {
                attempts++;
            }
        }

        public double DelaySeconds => Math.Min(120.0, Math.Pow(1.3, Math.Max(0, attempts - 1)));

        public Task DelayAsync(CancellationToken cancellationToken, bool log = true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var seconds = DelaySeconds;
            if (log)
                Console.WriteLine("Retrying in {0:F2} seconds.", seconds);
            return Task.Delay(TimeSpan.FromSeconds(seconds), cancellationToken);
        }
    }
}
