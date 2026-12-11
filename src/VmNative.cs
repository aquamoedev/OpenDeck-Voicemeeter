using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace OpenDeckVoicemeeter
{
    // Bind only the functions we use; notably NOT RunVoicemeeter or script commands.
    // ABI reference: https://github.com/vburel2018/Voicemeeter-SDK/blob/main/VoicemeeterRemote.h
    internal sealed class VmNative : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int NoArgs();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int OutInt(out int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int FloatReader([MarshalAs(UnmanagedType.LPStr)] string key, out float value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int FloatWriter([MarshalAs(UnmanagedType.LPStr)] string key, float value);
        // Even the wide-string API takes an ANSI parameter KEY. Only VALUES are UTF-16.
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int StringReader([MarshalAs(UnmanagedType.LPStr)] string key, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int StringWriter([MarshalAs(UnmanagedType.LPStr)] string key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] internal delegate int DescReader(int index, out int type, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder hardwareId);

        internal readonly NoArgs Login, Logout, Dirty, InputCount, OutputCount;
        internal readonly OutInt GetTypeCode;
        internal readonly FloatReader GetFloat;
        internal readonly FloatWriter SetFloat;
        internal readonly StringReader GetString;
        internal readonly StringWriter SetString;
        internal readonly DescReader InputDesc, OutputDesc;
        private IntPtr module;

        internal VmNative()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || IntPtr.Size != 8)
                throw new PlatformNotSupportedException("Voicemeeter Remote requires a Windows x64 process.");
            string path = FindDll();
            // Dependencies can come from the trusted install directory and System32,
            // never the plugin directory, working directory, PATH, or other user DLL dirs.
            module = LoadLibraryExW(path, IntPtr.Zero, 0x100 | 0x800);
            if (module == IntPtr.Zero)
            {
                int code = Marshal.GetLastWin32Error();
                throw new Win32Exception(code, "Could not load " + path + ": " + new Win32Exception(code).Message);
            }
            try
            {
                Login = Bind<NoArgs>("Login"); Logout = Bind<NoArgs>("Logout");
                Dirty = Bind<NoArgs>("IsParametersDirty"); GetTypeCode = Bind<OutInt>("GetVoicemeeterType");
                GetFloat = Bind<FloatReader>("GetParameterFloat"); SetFloat = Bind<FloatWriter>("SetParameterFloat");
                GetString = Bind<StringReader>("GetParameterStringW"); SetString = Bind<StringWriter>("SetParameterStringW");
                InputCount = Bind<NoArgs>("Input_GetDeviceNumber"); OutputCount = Bind<NoArgs>("Output_GetDeviceNumber");
                InputDesc = Bind<DescReader>("Input_GetDeviceDescW"); OutputDesc = Bind<DescReader>("Output_GetDeviceDescW");
            }
            catch { Dispose(); throw; }
        }

        private T Bind<T>(string suffix) where T : class
        {
            string symbol = "VBVMR_" + suffix;
            IntPtr entry = GetProcAddress(module, symbol);
            if (entry == IntPtr.Zero) throw new EntryPointNotFoundException("Installed Voicemeeter Remote DLL lacks " + symbol + ". Update Voicemeeter.");
            return (T)(object)Marshal.GetDelegateForFunctionPointer(entry, typeof(T));
        }

        private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VB:Voicemeeter {17359A74-1236-5467}";
        private const string FileName = "VoicemeeterRemote64.dll";

        // The vendor's example locates the DLL next to the HKLM-registered uninstaller.
        // Accept fully qualified local drive paths only. Never run the uninstall string.
        private static bool IsLocal(string path)
        {
            return !string.IsNullOrEmpty(path) && path.Length >= 3 &&
                ((path[0] >= 'a' && path[0] <= 'z') || (path[0] >= 'A' && path[0] <= 'Z')) &&
                path[1] == ':' && (path[2] == '\\' || path[2] == '/');
        }

        private static string UninstallerFolder(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            string text = command.Trim();
            if (text[0] == '"')
            {
                int end = text.IndexOf('"', 1);
                if (end < 0) return null;
                text = text.Substring(1, end - 1);
            }
            else
            {
                int end = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (end < 0) return null;
                text = text.Substring(0, end + 4);
            }
            if (!IsLocal(text) || !text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            return Path.GetDirectoryName(text);
        }

        private static string FindDll()
        {
            var folders = new List<string>();
            foreach (RegistryView view in new RegistryView[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (RegistryKey install = machine.OpenSubKey(UninstallKey, false))
                {
                    if (install == null) continue;
                    // Do not expand any caller-controlled environment variables in a registry path.
                    string command = install.GetValue("UninstallString", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    folders.Add(UninstallerFolder(command));
                    string location = install.GetValue("InstallLocation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (location != null) folders.Add(location.Trim().Trim('"'));
                }
            }
            foreach (Environment.SpecialFolder root in new Environment.SpecialFolder[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
            {
                string dir = Environment.GetFolderPath(root);
                if (IsLocal(dir)) folders.Add(Path.Combine(dir, "VB", "Voicemeeter"));
            }
            foreach (string folder in folders)
            {
                if (!IsLocal(folder)) continue;
                string path = Path.Combine(folder, FileName);
                if (File.Exists(path)) return Path.GetFullPath(path);
            }
            throw new FileNotFoundException("Cannot find " + FileName + " in the registered Voicemeeter installation or standard VB installation folders.");
        }

        public void Dispose()
        {
            if (module != IntPtr.Zero) { FreeLibrary(module); module = IntPtr.Zero; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string symbol);
        [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool FreeLibrary(IntPtr module);
    }
}
