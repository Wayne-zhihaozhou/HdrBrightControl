using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HdrBrightControl
{
    public static class TvCli
    {
        private static TvBrightnessService? _service;

        public static void Initialize(TvBrightnessService service)
        {
            _service = service;
        }

        public static void Configure(string tvIp)
        {
            _service?.Configure(tvIp);
        }

        public static async Task<TvResult> SetBrightnessAsync(int value)
        {
            return await _service!.SetBrightnessAsync(value).ConfigureAwait(false);
        }

        public static async Task<TvResult> ReadCurrentBrightnessAsync()
        {
            return await _service!.ReadCurrentBrightnessAsync().ConfigureAwait(false);
        }

        public static async Task<TvResult> TestConnectionAsync()
        {
            return await _service!.TestConnectionAsync().ConfigureAwait(false);
        }

        public static async Task<TvResult> PowerOffAsync()
        {
            return await _service!.PowerOffAsync().ConfigureAwait(false);
        }

        public static async Task<TvResult> PowerOnAsync()
        {
            return await _service!.PowerOnAsync().ConfigureAwait(false);
        }
        public static async Task<TvResult> ScreenOffAsync()
        {
            return await _service!.SetScreenOffAsync().ConfigureAwait(false);
        }

        public static async Task<TvResult> ScreenOnAsync()
        {
            return await _service!.SetScreenOnAsync().ConfigureAwait(false);
        }

        public static async Task<TvResult> PairAsync()
        {
            return await _service!.PairAsync().ConfigureAwait(false);
        }

        public static void Shutdown()
        {
            _service?.Shutdown();
        }
    }

    public readonly struct TvResult
    {
        public bool Success { get; }

        public string Detail { get; }

        public int? Brightness { get; }

        public TvResult(bool success, string detail, int? brightness = null)
        {
            Success = success;
            Detail = detail;
            Brightness = brightness;
        }
    }
}
