using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using CSCore.CoreAudioAPI;
using Microsoft.Win32;

namespace SoundManager
{
    internal static class Program
    {
        private static readonly AutomationHandler Handler = new AutomationHandler();

        private static List<string> _applications;
        private static List<AudioSessionManager2> _sessionManagers;
        private static MMDeviceEnumerator _deviceEnumerator;
        private static List<string> _deviceIds;
        private static volatile bool _deviceEventsDirty;
        private static readonly object InitSync = new object();
        private static bool _noActiveDevicesLogged;

        public static void Main(string[] args)
        {
            MinimizeConsole();
            AppDomain.CurrentDomain.UnhandledException += (sender, e) => Log.Error((Exception)e.ExceptionObject);

            var assembly = System.Reflection.Assembly.GetExecutingAssembly();
            Log.Info("SoundManager v{0} starting from {1}", assembly.GetName().Version, assembly.Location);

            var path = args.Length > 0
                ? args[0]
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Applications.txt");
            if (!File.Exists(path))
            {
                Log.Info("Applications file not found: {0}", path);
                return;
            }

            _applications = File.ReadAllLines(path, Encoding.UTF8)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(line => line.Trim())
                .ToList();
            Log.Info("Managing {0} application(s) from {1}", _applications.Count, path);

            SystemEvents.PowerModeChanged += SystemEvents_OnPowerChange;

            try
            {
                Init();
            }
            catch (Exception e)
            {
                Log.Error(e);
            }

            StartWatchdog();

            Console.ReadKey();
        }

        private static void StartWatchdog()
        {
            var watchdog = new Thread(() =>
            {
                while (true)
                {
                    Thread.Sleep(TimeSpan.FromSeconds(30));
                    try
                    {
                        lock (InitSync)
                        {
                            // SystemEvents Resume is not guaranteed after suspend; self-heal instead
                            bool tornDown = _sessionManagers == null || _sessionManagers.Count == 0;
                            bool devicesChanged = !tornDown && (_deviceEventsDirty || DevicesChanged());
                            if (tornDown || devicesChanged)
                            {
                                Reinit();
                                Log.Info(tornDown
                                    ? "Watchdog: session managers gone, re-initializing"
                                    : "Watchdog: active render devices changed, re-initializing");
                            }
                            _deviceEventsDirty = false;
                        }
                    }
                    catch (Exception e)
                    {
                        Log.Error(e);
                    }
                }
            })
            { IsBackground = true };
            watchdog.Start();
        }

        private static void Reinit()
        {
            lock (InitSync)
            {
                Dispose();
                Init();
            }
        }

        private static void Init()
        {
            _sessionManagers = GetDefaultAudioSessionManager2(DataFlow.Render).ToList();
            if (_sessionManagers.Count == 0)
            {
                if (!_noActiveDevicesLogged)
                {
                    Log.Info("No active render devices found");
                    _noActiveDevicesLogged = true;
                }
            }
            else
            {
                _noActiveDevicesLogged = false;
            }

            _deviceEnumerator.DeviceAdded += DeviceEnumerator_DeviceAdded;
            _deviceEnumerator.DeviceRemoved += DeviceEnumerator_DeviceRemoved;
            _deviceEnumerator.DefaultDeviceChanged += DeviceEnumerator_DefaultDeviceChanged;
            _deviceEnumerator.DeviceStateChanged += DeviceEnumerator_DeviceStateChanged;

            foreach (var sessionManager in _sessionManagers)
            {
                sessionManager.SessionCreated += AudioSession_SessionCreated;
            }

            foreach (var processHandler in GetProcesses(_applications, _sessionManagers))
            {
                Handler.AddProcessHandler(processHandler);
            }
            Handler.Init();
        }

        private static void Dispose()
        {
            if (_sessionManagers == null) return;
            foreach (var sessionManager in _sessionManagers)
            {
                try
                {
                    sessionManager.SessionCreated -= AudioSession_SessionCreated;
                }
                catch (CoreAudioAPIException e)
                {
                    Log.Error(e);
                }
                try
                {
                    sessionManager.Dispose();
                }
                catch (CoreAudioAPIException e)
                {
                    Log.Error(e);
                }
            }
            _sessionManagers = null;
            Handler.Dispose();
            if (_deviceEnumerator != null)
            {
                _deviceEnumerator.Dispose();
                _deviceEnumerator = null;
            }
        }

        private static IEnumerable<AudioSessionManager2> GetDefaultAudioSessionManager2(DataFlow dataFlow)
        {
            _deviceEnumerator = new MMDeviceEnumerator();
            var devices = _deviceEnumerator.EnumAudioEndpoints(dataFlow, DeviceState.Active).ToList();
            _deviceIds = devices.Select(device => device.DeviceID).ToList();
            foreach (var device in devices)
            {
                Log.Info("Device: {0}", device.FriendlyName);
                yield return AudioSessionManager2.FromMMDevice(device);
            }
        }

        private static List<ProcessHandler> GetProcesses(ICollection<string> names, List<AudioSessionManager2> sessionManagers)
        {
            var list = new List<ProcessHandler>();
            foreach (var sessionManager in sessionManagers)
            {
                using (var sessionEnumerator = sessionManager.GetSessionEnumerator())
                {
                    foreach (var session in sessionEnumerator)
                    {
                        ProcessHandler processHandler;
                        try
                        {
                            processHandler = new ProcessHandler(session);
                        }
                        catch (Exception e) when (e is ArgumentException || e is CoreAudioAPIException)
                        {
                            // Sessions linger briefly after their process exits; the dispose may fail too
                            string displayName;
                            try
                            {
                                displayName = session.DisplayName;
                            }
                            catch (Exception)
                            {
                                displayName = "?";
                            }
                            Log.Info("  Skipped session '{0}' ({1})", displayName, e.GetType().Name);
                            try
                            {
                                session.Dispose();
                            }
                            catch (CoreAudioAPIException)
                            {
                            }
                            continue;
                        }

                        if (names.Contains(processHandler.Process.ProcessName))
                        {
                            list.Add(processHandler);
                        }
                        else
                        {
                            processHandler.Dispose();
                        }
                    }
                }
            }

            return list;
        }

        private static void SystemEvents_OnPowerChange(object s, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                Log.Info("Resume - {0:F}", DateTime.Now);
                try
                {
                    Thread.Sleep(TimeSpan.FromSeconds(10));
                    Reinit();
                }
                catch (Exception exception)
                {
                    Log.Error(exception);
                }

            }
            else if (e.Mode == PowerModes.Suspend)
            {
                try
                {
                    Log.Info("Suspend - {0:F}", DateTime.Now);
                    Dispose();
                }
                catch (Exception exception)
                {
                    Log.Error(exception);
                }

            }
            else if (e.Mode == PowerModes.StatusChange)
            {
                Log.Info("StatusChange - {0:F}", DateTime.Now);
            }
        }

        private static void AudioSession_SessionCreated(object sender, SessionCreatedEventArgs e)
        {
            Log.Info("Audio_Session_Created - {0:F}", DateTime.Now);
            foreach (var processHandler in GetProcesses(_applications, _sessionManagers))
            {
                Handler.AddProcessHandler(processHandler);
            }
        }

        private static void DeviceEnumerator_DeviceAdded(object sender, DeviceNotificationEventArgs e)
        {
            Log.Info("Device added: {0}", e.DeviceId);
            _deviceEventsDirty = true;
        }

        private static void DeviceEnumerator_DeviceRemoved(object sender, DeviceNotificationEventArgs e)
        {
            Log.Info("Device removed: {0}", e.DeviceId);
            _deviceEventsDirty = true;
        }

        private static void DeviceEnumerator_DefaultDeviceChanged(object sender, DefaultDeviceChangedEventArgs e)
        {
            if (e.DataFlow == DataFlow.Render)
            {
                Log.Info("Default render device changed: {0}", e.DeviceId);
                _deviceEventsDirty = true;
            }
        }

        private static void DeviceEnumerator_DeviceStateChanged(object sender, DeviceStateChangedEventArgs e)
        {
            Log.Info("Device state changed: {0} -> {1}", e.DeviceId, e.DeviceState);
            _deviceEventsDirty = true;
        }

        private static bool DevicesChanged()
        {
            if (_deviceEnumerator == null || _deviceIds == null) return false;
            var current = _deviceEnumerator.EnumAudioEndpoints(DataFlow.Render, DeviceState.Active)
                .Select(device => device.DeviceID)
                .ToList();
            return !_deviceIds.SequenceEqual(current);
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        private static void MinimizeConsole()
        {
            ShowWindow(GetConsoleWindow(), 6); // SW_MINIMIZE
        }
    }
}