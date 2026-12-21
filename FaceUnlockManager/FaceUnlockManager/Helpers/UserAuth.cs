using System;
using System.Collections.Generic;
using System.DirectoryServices.AccountManagement;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace FaceUnlockManager {
    internal class UserAuth {

        private const int LOGON32_LOGON_INTERACTIVE = 2;
        private const int LOGON32_PROVIDER_DEFAULT = 0;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct USER_INFO_24 {
            [MarshalAs(UnmanagedType.Bool)]
            public bool usri24_internet_identity;
            public uint usri24_flags;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string? usri24_internet_provider_name;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string? usri24_internet_principal_name;
            public IntPtr usri24_user_sid;
        }

        [DllImport("Netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int NetUserGetInfo(
            [MarshalAs(UnmanagedType.LPWStr)] string? serverName,
            [MarshalAs(UnmanagedType.LPWStr)] string userName,
            int level,
            out IntPtr bufPtr);

        [DllImport("Netapi32.dll", ExactSpelling = true)]
        private static extern int NetApiBufferFree(IntPtr bufPtr);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LogonUser(
            string lpszUsername,
            string? lpszDomain,
            string lpszPassword,
            int dwLogonType,
            int dwLogonProvider,
            out IntPtr phToken);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        public enum AccountType {
            Local,
            MicrosoftAccount,
            Unknown
        }

        private static string? GetMicrosoftAccountEmail() {
            IntPtr bufferPtr = IntPtr.Zero;
            try {
                int result = NetUserGetInfo(null, Environment.UserName, 24, out bufferPtr);
                if (result == 0 && bufferPtr != IntPtr.Zero) {
                    USER_INFO_24 userInfo = Marshal.PtrToStructure<USER_INFO_24>(bufferPtr);
                    if (userInfo.usri24_internet_identity &&
                        !string.IsNullOrEmpty(userInfo.usri24_internet_principal_name) &&
                        userInfo.usri24_internet_principal_name.Contains("@")) {
                        return userInfo.usri24_internet_principal_name;
                    }
                }
            }
            catch {
                // Fall back to existing local detection below if NetUserGetInfo is unavailable
            }
            finally {
                if (bufferPtr != IntPtr.Zero) {
                    NetApiBufferFree(bufferPtr);
                }
            }
            return null;
        }

        public static bool IsPasswordlessOnlyEnabled() {
            try {
                using (RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\PasswordLess\Device")) {
                    if (key != null && key.GetValue("DevicePasswordLessBuildVersion") is int value) {
                        return value != 0;
                    }
                }
            }
            catch {
                return false;
            }
            return false;
        }

        public static AccountType GetCurrentAccountType() {
            string? msaEmail = GetMicrosoftAccountEmail();
            if (!string.IsNullOrEmpty(msaEmail)) {
                return AccountType.MicrosoftAccount;
            }

            string currentSamUser = Environment.UserName;

            try {
                using (PrincipalContext context = new PrincipalContext(ContextType.Machine)) {
                    UserPrincipal user = UserPrincipal.FindByIdentity(context, currentSamUser);

                    if (user != null) {
                        if (!string.IsNullOrEmpty(user.UserPrincipalName) && user.UserPrincipalName.Contains("@")) {
                            return AccountType.MicrosoftAccount;
                        }
                        return AccountType.Local;
                    }
                }
            }
            catch (Exception ex) {
                MessageBox.Show("Unable to detect user type : \n" + ex.Message, "Error");
                return AccountType.Unknown;
            }

            return AccountType.Unknown;
        }

        public static class AccountDetector {
            public static AccountType GetCurrentAccountType() {
                try {
                    WindowsIdentity identity = WindowsIdentity.GetCurrent();

                    if (identity == null || identity.User == null)
                        return AccountType.Unknown;

                    string sid = identity.User.Value;

                    // Microsoft personal accounts use SIDs beginning with S-1-12-1
                    if (sid.StartsWith("S-1-12-1")) {
                        return AccountType.MicrosoftAccount;
                    }

                    // Normal local Windows accounts use S-1-5-21-...
                    if (sid.StartsWith("S-1-5-21-")) {
                        return AccountType.Local;
                    }

                    return AccountType.Unknown;
                }
                catch {
                    return AccountType.Unknown;
                }
            }
        }

        public static string? GetCurrentUPN() {
            string? msaEmail = GetMicrosoftAccountEmail();
            if (!string.IsNullOrEmpty(msaEmail)) {
                return msaEmail;
            }

            string currentSamUser = Environment.UserName;

            try {
                using (PrincipalContext context = new PrincipalContext(ContextType.Machine)) {
                    UserPrincipal user = UserPrincipal.FindByIdentity(context, currentSamUser);

                    if (user != null) {
                        if (!string.IsNullOrEmpty(user.UserPrincipalName) && user.UserPrincipalName.Contains("@")) {
                            return user.UserPrincipalName;
                        }
                        else {
                            return null;
                        }
                    }
                    else {
                        return null;
                    }
                }
            }
            catch (Exception ex) {
                MessageBox.Show("Unable to detect user type : \n" + ex.Message, "Error");
                return null;
            }
        }


        public static async Task<bool> VerifyUsernamePassword(string username, string password) {
            if (GetCurrentAccountType() == AccountType.MicrosoftAccount) {
                return await Task.Run(() => {
                    IntPtr tokenHandle = IntPtr.Zero;
                    try {
                        bool success = LogonUser(
                            username,
                            "MicrosoftAccount",
                            password,
                            LOGON32_LOGON_INTERACTIVE,
                            LOGON32_PROVIDER_DEFAULT,
                            out tokenHandle);

                        if (!success) {
                            success = LogonUser(
                                username,
                                null,
                                password,
                                LOGON32_LOGON_INTERACTIVE,
                                LOGON32_PROVIDER_DEFAULT,
                                out tokenHandle);
                        }

                        if (success && tokenHandle != IntPtr.Zero) {
                            CloseHandle(tokenHandle);
                        }

                        return success;
                    }
                    catch (Exception) {
                        return false;
                    }
                });
            }

            return await Task.Run(() => {
                try {
                    using (PrincipalContext context = new PrincipalContext(ContextType.Machine)) {
                        return context.ValidateCredentials(username, password);
                    }
                }
                catch (Exception) {
                    return false;
                }
            });
        }

    }
}
