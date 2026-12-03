using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Creates deterministic, site and profile scoped readback changes for a browser session.
/// This is a detectable document script, not native Chromium farbling.
/// </summary>
public sealed class FingerprintProtectionService : IDisposable
{
    private const int KeyLength = 32;
    private byte[] _normalSessionKey = RandomNumberGenerator.GetBytes(KeyLength);
    private byte[] _privateSessionKey = RandomNumberGenerator.GetBytes(KeyLength);
    private bool _disposed;

    private const string ScriptTemplate = """
        (() => {
          'use strict';
          const mode = '__MODE__';
          const canvasParams = [__CANVAS_OFFSET__, __CANVAS_CHANNEL__, __CANVAS_MASK__];
          const webglParams = [__WEBGL_OFFSET__, __WEBGL_MASK__];
          const perturbBytes = (data, params) => {
            if (!data || typeof data.length !== 'number' || data.length < 4) return;
            const pixels = Math.floor(data.length / 4);
            const first = Math.min(pixels - 1, params[0] % Math.min(pixels, 64));
            for (let pixel = first; pixel < pixels; pixel += 1024) {
              const index = pixel * 4 + params[1];
              if (index < data.length) data[index] ^= params[2];
            }
          };
          const defineWrappedMethod = (prototype, name, wrap) => {
            if (!prototype) return;
            const descriptor = Object.getOwnPropertyDescriptor(prototype, name);
            if (!descriptor || typeof descriptor.value !== 'function') return;
            try {
              Object.defineProperty(prototype, name, { ...descriptor, value: wrap(descriptor.value) });
            } catch (_) { }
          };
          const patchReadback = prototype => defineWrappedMethod(prototype, 'getImageData', native => function(...args) {
            const result = Reflect.apply(native, this, args);
            try {
              if (result && result.data instanceof Uint8ClampedArray) {
                perturbBytes(result.data, [canvasParams[0], canvasParams[1], canvasParams[2]]);
              }
            } catch (_) { }
            return result;
          });
          const cloneWithNoise = (source, createCanvas) => {
            try {
              const clone = createCanvas(source.width, source.height);
              const context = clone.getContext('2d', { willReadFrequently: true });
              if (!context) return source;
              context.drawImage(source, 0, 0);
              const image = context.getImageData(0, 0, source.width, source.height);
              context.putImageData(image, 0, 0);
              return clone;
            } catch (_) {
              return source;
            }
          };
          const patchSerialization = (prototype, name, createCanvas) => defineWrappedMethod(prototype, name, native => function(...args) {
            const target = cloneWithNoise(this, createCanvas);
            return Reflect.apply(native, target, args);
          });
          const createHtmlCanvas = (width, height) => {
            const canvas = document.createElement('canvas');
            canvas.width = width;
            canvas.height = height;
            return canvas;
          };

          patchReadback(globalThis.CanvasRenderingContext2D && CanvasRenderingContext2D.prototype);
          patchReadback(globalThis.OffscreenCanvasRenderingContext2D && OffscreenCanvasRenderingContext2D.prototype);
          if (globalThis.HTMLCanvasElement) {
            patchSerialization(HTMLCanvasElement.prototype, 'toDataURL', createHtmlCanvas);
            patchSerialization(HTMLCanvasElement.prototype, 'toBlob', createHtmlCanvas);
          }
          if (globalThis.OffscreenCanvas) {
            patchSerialization(OffscreenCanvas.prototype, 'convertToBlob', (width, height) => new OffscreenCanvas(width, height));
          }

          const patchWebGL = prototype => {
            defineWrappedMethod(prototype, 'getExtension', native => function(name) {
              if (typeof name === 'string' && name.toLowerCase() === 'webgl_debug_renderer_info') return null;
              return Reflect.apply(native, this, arguments);
            });
            defineWrappedMethod(prototype, 'getSupportedExtensions', native => function(...args) {
              const extensions = Reflect.apply(native, this, args);
              return Array.isArray(extensions)
                ? extensions.filter(name => String(name).toLowerCase() !== 'webgl_debug_renderer_info')
                : extensions;
            });
            defineWrappedMethod(prototype, 'getParameter', native => function(parameter) {
              if (parameter === 0x9245 || parameter === 0x9246) return null;
              return Reflect.apply(native, this, arguments);
            });
            if (mode === 'strict') {
              defineWrappedMethod(prototype, 'readPixels', native => function(...args) {
                const result = Reflect.apply(native, this, args);
                const pixels = args[6];
                try {
                  if (args[4] === this.RGBA && args[5] === this.UNSIGNED_BYTE &&
                      args.length === 7 &&
                      (pixels instanceof Uint8Array || pixels instanceof Uint8ClampedArray)) {
                    perturbBytes(pixels, [webglParams[0], 0, webglParams[1]]);
                  }
                } catch (_) { }
                return result;
              });
            }
          };
          patchWebGL(globalThis.WebGLRenderingContext && WebGLRenderingContext.prototype);
          patchWebGL(globalThis.WebGL2RenderingContext && WebGL2RenderingContext.prototype);
        })();
        """;

    public string BuildDocumentScript(AppSettings settings, string? pageUrl, string? profileKey, bool isPrivate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return string.Empty;
        }

        var mode = FingerprintProtectionModeStore.GetMode(settings, uri.Host);
        if (mode == FingerprintProtectionMode.Disabled)
            return string.Empty;

        var masterKey = isPrivate ? _privateSessionKey : _normalSessionKey;
        var origin = uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        var profile = (isPrivate ? "private:" : "normal:") + (profileKey ?? string.Empty);
        var canvas = Derive(masterKey, profile, origin, "canvas-readback");
        var webgl = Derive(masterKey, profile, origin, "webgl-readback");
        try
        {
            return ScriptTemplate
                .Replace("__MODE__", mode == FingerprintProtectionMode.Strict ? "strict" : "balanced", StringComparison.Ordinal)
                .Replace("__CANVAS_OFFSET__", (canvas[0] % 64).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("__CANVAS_CHANNEL__", (canvas[1] % 3).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("__CANVAS_MASK__", ((canvas[2] % 2) + 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("__WEBGL_OFFSET__", (webgl[0] % 64).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("__WEBGL_MASK__", ((webgl[1] % 2) + 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(canvas);
            CryptographicOperations.ZeroMemory(webgl);
        }
    }

    public void ResetPrivateSession()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CryptographicOperations.ZeroMemory(_privateSessionKey);
        _privateSessionKey = RandomNumberGenerator.GetBytes(KeyLength);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        CryptographicOperations.ZeroMemory(_normalSessionKey);
        CryptographicOperations.ZeroMemory(_privateSessionKey);
        _disposed = true;
    }

    private static byte[] Derive(byte[] key, params string[] fields)
    {
        using var buffer = new MemoryStream();
        Span<byte> length = stackalloc byte[sizeof(int)];
        foreach (var field in fields)
        {
            var value = Encoding.UTF8.GetBytes(field);
            BinaryPrimitives.WriteInt32LittleEndian(length, value.Length);
            buffer.Write(length);
            buffer.Write(value);
        }

        return HMACSHA256.HashData(key, buffer.ToArray());
    }
}
