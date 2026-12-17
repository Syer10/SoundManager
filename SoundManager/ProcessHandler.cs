using System;
using System.Diagnostics;
using CSCore.CoreAudioAPI;

namespace SoundManager
{
    public class ProcessHandler : IDisposable
    {
        private bool _disposed;

        public Process Process { get; }
        public SimpleAudioVolume SimpleVolume { get; }
        public AudioSessionControl2 SessionControl { get; }

        public ProcessHandler(Process process, SimpleAudioVolume simpleVolume, AudioSessionControl2 sessionControl)
        {
            Process = process;
            SimpleVolume = simpleVolume;
            SessionControl = sessionControl;
        }
        
        public ProcessHandler(SimpleAudioVolume simpleVolume, AudioSessionControl2 sessionControl)
        {
            Process = Process.GetProcessById(sessionControl.ProcessID);
            SimpleVolume = simpleVolume;
            SessionControl = sessionControl;
        }
        
        public ProcessHandler(AudioSessionControl session)
        {
            SimpleVolume = session.QueryInterface<SimpleAudioVolume>();
            SessionControl = session.QueryInterface<AudioSessionControl2>();
            Process = Process.GetProcessById(SessionControl.ProcessID);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                Process.Dispose();
            }
            catch (Exception e)
            {
                Log.Error(e);
            }
            if (!SimpleVolume.IsDisposed)
            {
                try
                {
                    SimpleVolume.Dispose();
                }
                catch (CoreAudioAPIException e)
                {
                    Log.Error(e);
                }
            }
            if (!SessionControl.IsDisposed)
            {
                try
                {
                    SessionControl.Dispose();
                }
                catch (CoreAudioAPIException e)
                {
                    Log.Error(e);
                }
            }
        }
    }
}