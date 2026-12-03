using System;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace System_Monitor.Services
{
    internal static class CpuTemperatureHelperNative
    {
        private const uint PipeAccessDuplex = 0x00000003;
        private const uint FileFlagOverlapped = 0x40000000;
        private const uint FileFlagFirstPipeInstance = 0x00080000;
        private const uint PipeTypeByte = 0x00000000;
        private const uint PipeReadModeByte = 0x00000000;
        private const uint PipeWait = 0x00000000;
        private const uint PipeRejectRemoteClients = 0x00000008;

        internal static NamedPipeServerStream CreateServer(string pipeName, string userSid)
        {
            var sddl = $"D:P(A;;GA;;;{userSid})(A;;GA;;;SY)(A;;GA;;;BA)";
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out var descriptor, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var attributes = new SecurityAttributes
                {
                    Length = Marshal.SizeOf<SecurityAttributes>(),
                    SecurityDescriptor = descriptor,
                    InheritHandle = 0,
                };
                var attributesPointer = Marshal.AllocHGlobal(Marshal.SizeOf<SecurityAttributes>());
                try
                {
                    Marshal.StructureToPtr(attributes, attributesPointer, false);
                    var handle = CreateNamedPipe(
                        $"\\\\.\\pipe\\{pipeName}",
                        PipeAccessDuplex | FileFlagFirstPipeInstance | FileFlagOverlapped,
                        PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients,
                        1, 4096, 4096, 0, attributesPointer);
                    if (handle.IsInvalid)
                    {
                        var error = Marshal.GetLastWin32Error();
                        handle.Dispose();
                        throw new Win32Exception(error);
                    }
                    return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
                }
                finally
                {
                    Marshal.FreeHGlobal(attributesPointer);
                }
            }
            finally
            {
                LocalFree(descriptor);
            }
        }

        internal static bool TryGetPipeClientProcessId(SafePipeHandle pipe, out uint processId) =>
            GetNamedPipeClientProcessId(pipe, out processId);

        internal static bool TryGetPipeServerProcessId(SafePipeHandle pipe, out uint processId) =>
            GetNamedPipeServerProcessId(pipe, out processId);

        internal static ClientTokenInfo ReadClientToken(SafePipeHandle pipe, uint processId)
        {
            var process = OpenProcess(0x1000, false, processId);
            var processTokenOpenError = 0;
            if (!process.IsInvalid && OpenProcessToken(process, 0x0008, out var processToken))
            {
                using (processToken)
                using (process)
                    return ReadToken(processToken, processId, 0);
            }
            processTokenOpenError = Marshal.GetLastWin32Error();
            process.Dispose();

            if (!ImpersonateNamedPipeClient(pipe))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (!OpenThreadToken(GetCurrentThread(), 0x0008, true, out var threadToken))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                using (threadToken)
                    return ReadToken(threadToken, processId, processTokenOpenError);
            }
            finally
            {
                RevertToSelf();
            }
        }

        private static ClientTokenInfo ReadToken(SafeAccessTokenHandle token, uint processId, int processTokenOpenError)
        {
            var sid = ReadUserSid(token);
            var elevationSize = sizeof(uint);
            var elevationBuffer = Marshal.AllocHGlobal(elevationSize);
            try
            {
                if (!GetTokenInformation(token, 20, elevationBuffer, elevationSize, out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                var elevated = Marshal.ReadInt32(elevationBuffer) != 0;
                if (!ProcessIdToSessionId(processId, out var sessionId))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return new ClientTokenInfo(sid, elevated, sessionId, processTokenOpenError != 0, processTokenOpenError);
            }
            finally { Marshal.FreeHGlobal(elevationBuffer); }
        }

        private static string ReadUserSid(SafeAccessTokenHandle token)
        {
            GetTokenInformation(token, 1, IntPtr.Zero, 0, out var required);
            var buffer = Marshal.AllocHGlobal(required);
            try
            {
                if (!GetTokenInformation(token, 1, buffer, checked((int)required), out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                var sidPointer = Marshal.ReadIntPtr(buffer);
                if (!ConvertSidToStringSid(sidPointer, out var stringSid))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                try { return Marshal.PtrToStringUni(stringSid) ?? throw new InvalidOperationException("Client token SID is empty."); }
                finally { LocalFree(stringSid); }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        internal static string CurrentUserSid() => WindowsIdentity.GetCurrent().User?.Value
            ?? throw new InvalidOperationException("Current widget user SID is unavailable.");

        internal static bool TryGetHelperServerProcessId(SafePipeHandle pipe, out uint pid) =>
            GetNamedPipeServerProcessId(pipe, out pid);

        internal static string GetProcessUserSid(uint processId)
        {
            using var process = OpenProcess(0x1000, false, processId);
            if (process.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!OpenProcessToken(process, 0x0008, out var token))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            using (token)
                return ReadUserSid(token);
        }

        internal readonly record struct ClientTokenInfo(string UserSid, bool IsElevated, uint SessionId, bool UsedImpersonationFallback, int ProcessTokenOpenError);

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            public int Length;
            public IntPtr SecurityDescriptor;
            public int InheritHandle;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateNamedPipeW")]
        private static extern SafePipeHandle CreateNamedPipe(string name, uint openMode, uint pipeMode, uint maxInstances,
            uint outBufferSize, uint inBufferSize, uint defaultTimeout, IntPtr securityAttributes);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out IntPtr descriptor, out uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr memory);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, uint processId);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, IntPtr information,
            int informationLength, out int returnLength);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true, EntryPoint = "ConvertSidToStringSidW")]
        private static extern bool ConvertSidToStringSid(IntPtr sid, out IntPtr stringSid);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ImpersonateNamedPipeClient(SafePipeHandle pipe);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenThreadToken(IntPtr thread, uint access, bool openAsSelf, out SafeAccessTokenHandle token);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentThread();
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool RevertToSelf();
    }
}
