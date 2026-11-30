using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CodeTogether.VisualStudio
{
    internal static class WindowsPingAudio
    {
        private const int HeaderBytes = 44;
        private const int Done = 1;
        private static readonly List<Voice> Voices = new();
        private static readonly uint HeaderSize = (uint)Marshal.SizeOf<WaveHeader>();
        private static readonly int FlagsOffset = Marshal.OffsetOf<WaveHeader>(nameof(WaveHeader.Flags)).ToInt32();
        private static IntPtr _pingDevice;
        private static WaveFormat _pingFormat;

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormat
        {
            internal ushort Format, Channels;
            internal uint Rate, BytesPerSecond;
            internal ushort BlockAlign, BitsPerSample, ExtraSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHeader
        {
            internal IntPtr Data;
            internal uint Length, BytesRecorded;
            internal IntPtr User;
            internal uint Flags, Loops;
            internal IntPtr Next, Reserved;
        }

        private sealed class Voice
        {
            internal IntPtr Device, Header;
            internal GCHandle Buffer;
            internal bool Prepared, Submitted, OwnsDevice;
        }

        [DllImport("winmm.dll")] private static extern uint waveOutOpen(out IntPtr device, uint deviceId, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] private static extern uint waveOutPrepareHeader(IntPtr device, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveOutWrite(IntPtr device, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveOutUnprepareHeader(IntPtr device, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern uint waveOutReset(IntPtr device);
        [DllImport("winmm.dll")] private static extern uint waveOutClose(IntPtr device);

        private static bool TryPlay(byte[] wave)
        {
            if (wave == null || wave.Length <= HeaderBytes) return false;
            CollectFinished();
            WaveFormat format = ReadFormat(wave);
            return Open(ref format, out IntPtr device) && Submit(device, wave, true);
        }

        internal static bool Play(byte[] wave)
        {
            if (!IsPcm(wave)) return false;
            CollectFinished();
            WaveFormat format = ReadFormat(wave);
            if (_pingDevice != IntPtr.Zero && (_pingFormat.Rate != format.Rate || _pingFormat.Channels != format.Channels ||
                _pingFormat.Format != format.Format || _pingFormat.BitsPerSample != format.BitsPerSample))
            {
                ResetPing();
                if (_pingDevice != IntPtr.Zero) return false;
            }
            if (_pingDevice == IntPtr.Zero)
            {
                if (!Open(ref format, out IntPtr device)) return false;
                _pingDevice = device;
                _pingFormat = format;
            }

            // Let the current ping finish and queue one more without piling up rapid clicks.
            int pending = 0;
            for (int i = 0; i < Voices.Count; i++)
                if (!Voices[i].OwnsDevice && Voices[i].Submitted) pending++;
            if (pending >= 2 || Submit(_pingDevice, wave, false)) return true;

            ResetPing();
            return TryPlay(wave);
        }

        internal static bool IsPcm(byte[] wave) => wave != null && wave.Length > HeaderBytes &&
            BitConverter.ToUInt32(wave, 0) == 0x46464952 && BitConverter.ToUInt32(wave, 8) == 0x45564157 &&
            BitConverter.ToUInt32(wave, 12) == 0x20746d66 && BitConverter.ToInt32(wave, 16) == 16 &&
            BitConverter.ToUInt16(wave, 20) == 1 && BitConverter.ToUInt16(wave, 34) == 16 &&
            BitConverter.ToUInt32(wave, 36) == 0x61746164 && BitConverter.ToInt32(wave, 40) == wave.Length - HeaderBytes;

        internal static byte[] Scale(byte[] wave, double volume)
        {
            if (!IsPcm(wave)) return wave;
            for (int i = HeaderBytes; i + 1 < wave.Length; i += sizeof(short))
            {
                short sample = (short)Math.Round(BitConverter.ToInt16(wave, i) * volume);
                wave[i] = unchecked((byte)sample);
                wave[i + 1] = unchecked((byte)(sample >> 8));
            }
            return wave;
        }

        private static WaveFormat ReadFormat(byte[] wave) =>
            new WaveFormat
            {
                Format = BitConverter.ToUInt16(wave, 20), Channels = BitConverter.ToUInt16(wave, 22),
                Rate = BitConverter.ToUInt32(wave, 24), BytesPerSecond = BitConverter.ToUInt32(wave, 28),
                BlockAlign = BitConverter.ToUInt16(wave, 32), BitsPerSample = BitConverter.ToUInt16(wave, 34)
            };

        private static bool Open(ref WaveFormat format, out IntPtr device) =>
            waveOutOpen(out device, uint.MaxValue, ref format, IntPtr.Zero, IntPtr.Zero, 0) == 0;

        private static bool Submit(IntPtr device, byte[] wave, bool ownsDevice)
        {
            var voice = new Voice { Device = device, OwnsDevice = ownsDevice };
            try
            {
                voice.Buffer = GCHandle.Alloc(wave, GCHandleType.Pinned);
                voice.Header = Marshal.AllocHGlobal((int)HeaderSize);
                var header = new WaveHeader { Data = IntPtr.Add(voice.Buffer.AddrOfPinnedObject(), HeaderBytes), Length = (uint)(wave.Length - HeaderBytes) };
                Marshal.StructureToPtr(header, voice.Header, false);
                voice.Prepared = waveOutPrepareHeader(device, voice.Header, HeaderSize) == 0;
                voice.Submitted = voice.Prepared && waveOutWrite(device, voice.Header, HeaderSize) == 0;
                return voice.Submitted;
            }
            finally
            {
                if (voice.Submitted || !Release(voice)) Voices.Add(voice);
            }
        }

        internal static void CollectFinished()
        {
            for (int i = Voices.Count - 1; i >= 0; i--)
            {
                Voice voice = Voices[i];
                if ((!voice.Submitted || (Marshal.ReadInt32(voice.Header, FlagsOffset) & Done) != 0) && Release(voice)) Voices.RemoveAt(i);
            }
        }

        internal static void Stop()
        {
            ResetPing();
            for (int i = Voices.Count - 1; i >= 0; i--)
            {
                Voice voice = Voices[i];
                if (!voice.OwnsDevice) continue;
                waveOutReset(voice.Device);
                if (Release(voice)) Voices.RemoveAt(i);
            }
        }

        private static void ResetPing()
        {
            if (_pingDevice == IntPtr.Zero) return;
            waveOutReset(_pingDevice);
            CollectFinished();
            if (waveOutClose(_pingDevice) == 0) _pingDevice = IntPtr.Zero;
        }

        private static bool Release(Voice voice)
        {
            // Keep the pinned buffer alive while the device still owns the header.
            if (voice.Prepared && waveOutUnprepareHeader(voice.Device, voice.Header, HeaderSize) != 0) return false;
            if (voice.OwnsDevice) waveOutClose(voice.Device);
            if (voice.Header != IntPtr.Zero) Marshal.FreeHGlobal(voice.Header);
            if (voice.Buffer.IsAllocated) voice.Buffer.Free();
            return true;
        }

    }
}
