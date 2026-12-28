#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace ShareX.HelpersLib
{
    public class MutexManager : IDisposable
    {
        public bool HasHandle { get; private set; }

        private Mutex mutex;
        private FileStream lockFile;

        public MutexManager(string mutexName) : this(mutexName, Timeout.Infinite)
        {
        }

        public MutexManager(string mutexName, int timeout)
        {
            if (!OperatingSystem.IsWindows())
            {
                lockFile = AcquireLock(mutexName, timeout);
                HasHandle = lockFile != null;
                return;
            }

            mutex = new Mutex(false, mutexName);

            try
            {
                HasHandle = mutex.WaitOne(timeout, false);
            }
            catch (AbandonedMutexException)
            {
                HasHandle = true;
            }
        }

        // Named mutexes on Linux are limited to one terminal session, so a file lock is used instead.
        // The system releases it when the process ends. The file itself stays, because deleting it would allow two owners.
        private static FileStream AcquireLock(string name, int timeout)
        {
            string path = DesktopIntegration.GetRuntimePath(name) + ".lock";
            Stopwatch timer = Stopwatch.StartNew();

            while (true)
            {
                try
                {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException) when (File.Exists(path))
                {
                    if (timeout != Timeout.Infinite && timer.ElapsedMilliseconds >= timeout)
                    {
                        return null;
                    }

                    Thread.Sleep(50);
                }
            }
        }

        public static bool IsRunning(string mutexName)
        {
            try
            {
                if (!OperatingSystem.IsWindows())
                {
                    using (FileStream file = AcquireLock(mutexName, 0))
                    {
                        return file == null;
                    }
                }

                using (Mutex mutex = new Mutex(false, mutexName, out bool createdNew))
                {
                    return !createdNew;
                }
            }
            catch
            {
            }

            return false;
        }

        public void Dispose()
        {
            lockFile?.Dispose();

            if (mutex != null)
            {
                if (HasHandle)
                {
                    mutex.ReleaseMutex();
                }

                mutex.Dispose();
            }
        }
    }
}