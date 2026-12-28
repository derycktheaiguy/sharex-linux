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

using Newtonsoft.Json.Serialization;
using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ShareX.HelpersLib
{
    public class DPAPIEncryptedStringValueProvider : IValueProvider
    {
        private const string encryptedTag = "$DPAPIEncrypted$";

        // Secrets that could not be decrypted are written back unchanged, so a missing key does not erase them on the next save.
        private static readonly ConditionalWeakTable<object, ConcurrentDictionary<string, string>> unreadableValues = new();

        private PropertyInfo targetProperty;

        public DPAPIEncryptedStringValueProvider(PropertyInfo targetProperty)
        {
            this.targetProperty = targetProperty;
        }

        public object GetValue(object target)
        {
            string value = (string)targetProperty.GetValue(target);

            if (!string.IsNullOrEmpty(value))
            {
                if (unreadableValues.TryGetValue(target, out ConcurrentDictionary<string, string> replaced))
                {
                    replaced.TryRemove(targetProperty.Name, out _);
                }

                try
                {
                    value = encryptedTag + DPAPI.Encrypt(value);
                }
                catch when (OperatingSystem.IsWindows())
                {
                    // Elsewhere the save fails instead of writing the secret in plain text.
                }
            }
            else if (unreadableValues.TryGetValue(target, out ConcurrentDictionary<string, string> values) &&
                values.TryGetValue(targetProperty.Name, out string encryptedValue))
            {
                return encryptedValue;
            }

            return value;
        }

        public void SetValue(object target, object value)
        {
            string text = (string)value;

            if (!string.IsNullOrEmpty(text) && text.StartsWith(encryptedTag))
            {
                try
                {
                    string encryptedString = text.Substring(encryptedTag.Length);
                    text = DPAPI.Decrypt(encryptedString);
                }
                catch (Exception e)
                {
                    DebugHelper.WriteException(e, $"Unable to decrypt {targetProperty.Name}.");

                    if (!OperatingSystem.IsWindows())
                    {
                        unreadableValues.GetOrCreateValue(target)[targetProperty.Name] = text;
                    }

                    text = null;
                }
            }

            targetProperty.SetValue(target, text);
        }
    }
}