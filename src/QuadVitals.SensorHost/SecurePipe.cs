using System;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using QuadVitals.Core;

namespace QuadVitals.Agent
{
    /// <summary>
    /// Creates the sensor pipe with its DACL already in place.
    ///
    /// <c>NamedPipeServerStream.SetAccessControl</c> cannot be used here: the stream is created
    /// without a security descriptor, so its handle has no WRITE_DAC and the call fails with
    /// "operation not permitted" (measured). The default DACL then belongs to the elevated creator,
    /// which is why the unelevated agent was refused. Creating the pipe through CreateNamedPipe with
    /// a SECURITY_ATTRIBUTES is the only way to set the DACL at creation time.
    /// </summary>
    internal static class SecurePipe
    {
        private const uint PipeAccessDuplex = 0x00000003;
        private const uint PipeTypeByte = 0x00000000;
        private const uint PipeReadmodeByte = 0x00000000;
        private const uint PipeWait = 0x00000000;
        private const uint SddlRevision1 = 1;
        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            public int Length;
            public IntPtr Descriptor;
            public int InheritHandle;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(
            string sddl, uint revision, out IntPtr descriptor, out uint size);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateNamedPipe(
            string name, uint openMode, uint pipeMode, uint maxInstances,
            uint outBufferSize, uint inBufferSize, uint defaultTimeout,
            ref SecurityAttributes attributes);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr handle);

        /// <summary>Current user, SYSTEM and Administrators. Another local account cannot connect.</summary>
        internal static string SddlFor(string userSid)
        {
            return "D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;" + userSid + ")";
        }

        internal static NamedPipeServerStream CreateServer(string pipeName)
        {
            string userSid = WindowsIdentity.GetCurrent().User.Value;
            IntPtr descriptor;
            uint size;
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor(
                    SddlFor(userSid), SddlRevision1, out descriptor, out size))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "cannot build the pipe DACL");
            }

            try
            {
                SecurityAttributes attributes = new SecurityAttributes
                {
                    Length = Marshal.SizeOf(typeof(SecurityAttributes)),
                    Descriptor = descriptor,
                    InheritHandle = 0
                };

                IntPtr handle = CreateNamedPipe(
                    @"\\.\pipe\" + pipeName,
                    PipeAccessDuplex,
                    PipeTypeByte | PipeReadmodeByte | PipeWait,
                    1,
                    4096,
                    SensorProtocol.FrameSize,
                    0,
                    ref attributes);

                if (handle == IntPtr.Zero || handle == InvalidHandleValue)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "cannot create the sensor pipe");
                }

                SafePipeHandle safe = new SafePipeHandle(handle, true);
                return new NamedPipeServerStream(PipeDirection.InOut, false, false, safe);
            }
            finally
            {
                LocalFree(descriptor);
            }
        }

        /// <summary>Test seam: the DACL names the user account plus SYSTEM and Administrators.</summary>
        internal static bool SddlMentionsUser(string sddl, string userSid)
        {
            if (string.IsNullOrEmpty(sddl) || string.IsNullOrEmpty(userSid)) return false;
            return sddl.IndexOf(";;;" + userSid + ")", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   sddl.IndexOf(";;;SY)", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   sddl.IndexOf(";;;BA)", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
