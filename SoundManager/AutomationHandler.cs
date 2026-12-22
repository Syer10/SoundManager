using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Windows.Automation;
using CSCore.CoreAudioAPI;
using Microsoft.Win32;

namespace SoundManager
{
    public class AutomationHandler : IDisposable
    {
        private readonly object _sync = new object();
        private List<ProcessHandler> Processes { get; } = new List<ProcessHandler>();
        private bool _focusHandlerAttached;

        public void Init()
        {
            lock (_sync)
            {
                SystemEvents.SessionSwitch += SystemEvents_SessionSwitch;
                if (!_focusHandlerAttached)
                {
                    Automation.AddAutomationFocusChangedEventHandler(OnFocusChangedHandler);
                    _focusHandlerAttached = true;
                }
            }
        }

        public void AddProcessHandler(ProcessHandler processHandler)
        {
            lock (_sync)
            {
                if (
                    Processes.Any(otherProcessHandler =>
                            processHandler.Process.Id == otherProcessHandler.Process.Id &&
                            processHandler.SessionControl.SessionIdentifier == otherProcessHandler.SessionControl.SessionIdentifier
                        )
                    )
                {
                    Log.Info("  Duplicate handler for {0} on session {1} - discarded", processHandler.Process.ProcessName, processHandler.SessionControl.SessionIdentifier);
                    processHandler.Dispose();
                    return;
                }

                Log.Info("  Adding audio handler for {0}", processHandler.Process.ProcessName);
                processHandler.Process.EnableRaisingEvents = true;
                processHandler.Process.Exited += delegate
                {
                    lock (_sync)
                    {
                        Log.Info("  Removing audio handler for {0}", processHandler.Process.ProcessName);
                        Processes.Remove(processHandler);
                        processHandler.Dispose();
                    }
                };
                Processes.Add(processHandler);
            }
        }

        [SuppressMessage("ReSharper.DPA", "DPA0002: Excessive memory allocations in SOH", MessageId = "type: SystemProcessInformation")]
        private void OnFocusChangedHandler(object src, AutomationFocusChangedEventArgs args)
        {
            // Exceptions escaping into the UIA native callback kill the event sink silently
            try
            {
                var element = src as AutomationElement;
                if (element == null) return;

                var processId = element.Current.ProcessId;
                Process process;
                try
                {
                    process = Process.GetProcessById(processId);
                }
                catch (ArgumentException)
                {
                    Log.Info("  Focus event for exited process {0}", processId);
                    return;
                }

                Log.Info("  Focus: {0} (pid {1})", process.ProcessName, processId);

                using (process)
                {
                    List<ProcessHandler> removedHandlers = null;
                    lock (_sync)
                    {
                        bool stateChanged = false;
                        bool focusedIsManaged = false;
                        foreach (var processHandler in Processes)
                        {
                            if (processHandler.Process.HasExited || processHandler.SessionControl.IsDisposed)
                            {
                                Log.Info("  Removing audio handler for {0}", processHandler.Process.ProcessName);
                                processHandler.Dispose();
                                if (removedHandlers == null)
                                {
                                    removedHandlers = new List<ProcessHandler>();
                                }
                                removedHandlers.Add(processHandler);
                                stateChanged = true;
                            }
                            else
                            {
                                try
                                {
                                    if (processHandler.Process.ProcessName == process.ProcessName)
                                    {
                                        focusedIsManaged = true;
                                        if (processHandler.SimpleVolume.IsMuted)
                                        {
                                            Log.Info("  Unmuting: {0}", processHandler.Process.ProcessName);
                                            processHandler.SimpleVolume.IsMuted = false;
                                            stateChanged = true;
                                        }
                                    }
                                    else if (!processHandler.SimpleVolume.IsMuted)
                                    {
                                        Log.Info("  Muting: {0}", processHandler.Process.ProcessName);
                                        processHandler.SimpleVolume.IsMuted = true;
                                        stateChanged = true;
                                    }
                                }
                                catch (CoreAudioAPIException e)
                                {
                                    // The session died underneath us (common after resume); drop it and let SessionCreated re-add it
                                    Log.Info("  Removing audio handler for {0} (session gone: {1})", processHandler.Process.ProcessName, e.Message);
                                    processHandler.Dispose();
                                    if (removedHandlers == null)
                                    {
                                        removedHandlers = new List<ProcessHandler>();
                                    }
                                    removedHandlers.Add(processHandler);
                                    stateChanged = true;
                                }
                            }
                        }

                        // Only log focus changes that matter, so Tab-within-app events stay quiet
                        if (stateChanged || focusedIsManaged)
                        {
                            Log.Info("  Focus state: {0} (pid {1})", process.ProcessName, processId);
                        }

                        if (removedHandlers != null)
                        {
                            foreach (var removedHandler in removedHandlers)
                            {
                                Processes.Remove(removedHandler);
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error(e);
            }
        }

        private void SystemEvents_SessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            Log.Info("System_Events_Session_Switch ({0}) - {1:F}", e.Reason, DateTime.Now);
            if (e.Reason == SessionSwitchReason.SessionLock)
            {
                int muted = 0;
                lock (_sync)
                {
                    foreach (var processHandler in Processes.Where(processHandler => !processHandler.SessionControl.IsDisposed))
                    {
                        processHandler.SimpleVolume.IsMuted = true;
                        muted++;
                    }
                }
                Log.Info("  Muted {0} handler(s) on lock", muted);

                if (_focusHandlerAttached)
                {
                    Automation.RemoveAutomationFocusChangedEventHandler(OnFocusChangedHandler);
                    _focusHandlerAttached = false;
                }
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock)
            {
                if (!_focusHandlerAttached)
                {
                    Automation.AddAutomationFocusChangedEventHandler(OnFocusChangedHandler);
                    _focusHandlerAttached = true;
                }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                foreach (var processHandler in Processes)
                {
                    processHandler.Dispose();
                }
                Processes.Clear();
                SystemEvents.SessionSwitch -= SystemEvents_SessionSwitch;
                if (_focusHandlerAttached)
                {
                    Automation.RemoveAutomationFocusChangedEventHandler(OnFocusChangedHandler);
                    _focusHandlerAttached = false;
                }
            }
        }
    }
}