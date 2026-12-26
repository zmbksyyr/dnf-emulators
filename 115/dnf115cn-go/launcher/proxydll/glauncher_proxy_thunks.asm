OPTION CASEMAP:NONE

EXTERN g_orig_GLauncherFree:QWORD
EXTERN g_orig_GLauncherInitialize:QWORD
EXTERN g_orig_GLauncherInitialize2:QWORD
EXTERN g_orig_GLauncherInitialize3:QWORD
EXTERN g_orig_GLauncherSetLogger:QWORD
EXTERN g_orig_GLauncherSetLauncherEventCallback:QWORD
EXTERN g_orig_GLauncherGetInstallChannelInfo:QWORD
EXTERN g_orig_GLauncherGetInstallChannelInfo3:QWORD
EXTERN g_orig_GLauncherGetConfigChannelID:QWORD
EXTERN g_orig_GLauncherGetLoginFrom:QWORD
EXTERN g_orig_GLauncherGetMapleID:QWORD
EXTERN g_orig_GLauncherGetMapleUrl:QWORD
EXTERN g_orig_GLauncherGetMsdkWebTokenEncodeUrl:QWORD
EXTERN g_orig_GLauncherAsyncAutoLogin:QWORD
EXTERN g_orig_GLauncherAsyncCheckUpgrade:QWORD
EXTERN g_orig_GLauncherAsyncGameEventNotify:QWORD
EXTERN g_orig_GLauncherAsyncGetGameAccountLoginStr:QWORD
EXTERN g_orig_GLauncherAsyncGetMsdkWebTokenEncodeUrl:QWORD
EXTERN g_orig_GLauncherAsyncSetGameHwnd:QWORD
EXTERN g_orig_GLauncherReportPlayerAction:QWORD

.code
GLauncherFree PROC
    jmp qword ptr [g_orig_GLauncherFree]
GLauncherFree ENDP

GLauncherInitialize PROC
    jmp qword ptr [g_orig_GLauncherInitialize]
GLauncherInitialize ENDP

GLauncherInitialize2 PROC
    jmp qword ptr [g_orig_GLauncherInitialize2]
GLauncherInitialize2 ENDP

GLauncherInitialize3 PROC
    jmp qword ptr [g_orig_GLauncherInitialize3]
GLauncherInitialize3 ENDP

GLauncherSetLogger PROC
    jmp qword ptr [g_orig_GLauncherSetLogger]
GLauncherSetLogger ENDP

GLauncherSetLauncherEventCallback PROC
    jmp qword ptr [g_orig_GLauncherSetLauncherEventCallback]
GLauncherSetLauncherEventCallback ENDP

GLauncherGetInstallChannelInfo PROC
    jmp qword ptr [g_orig_GLauncherGetInstallChannelInfo]
GLauncherGetInstallChannelInfo ENDP

GLauncherGetInstallChannelInfo3 PROC
    jmp qword ptr [g_orig_GLauncherGetInstallChannelInfo3]
GLauncherGetInstallChannelInfo3 ENDP

GLauncherGetConfigChannelID PROC
    jmp qword ptr [g_orig_GLauncherGetConfigChannelID]
GLauncherGetConfigChannelID ENDP

GLauncherGetLoginFrom PROC
    jmp qword ptr [g_orig_GLauncherGetLoginFrom]
GLauncherGetLoginFrom ENDP

GLauncherGetMapleID PROC
    jmp qword ptr [g_orig_GLauncherGetMapleID]
GLauncherGetMapleID ENDP

GLauncherGetMapleUrl PROC
    jmp qword ptr [g_orig_GLauncherGetMapleUrl]
GLauncherGetMapleUrl ENDP

GLauncherGetMsdkWebTokenEncodeUrl PROC
    jmp qword ptr [g_orig_GLauncherGetMsdkWebTokenEncodeUrl]
GLauncherGetMsdkWebTokenEncodeUrl ENDP

GLauncherAsyncAutoLogin PROC
    jmp qword ptr [g_orig_GLauncherAsyncAutoLogin]
GLauncherAsyncAutoLogin ENDP

GLauncherAsyncCheckUpgrade PROC
    jmp qword ptr [g_orig_GLauncherAsyncCheckUpgrade]
GLauncherAsyncCheckUpgrade ENDP

GLauncherAsyncGameEventNotify PROC
    jmp qword ptr [g_orig_GLauncherAsyncGameEventNotify]
GLauncherAsyncGameEventNotify ENDP

GLauncherAsyncGetGameAccountLoginStr PROC
    jmp qword ptr [g_orig_GLauncherAsyncGetGameAccountLoginStr]
GLauncherAsyncGetGameAccountLoginStr ENDP

GLauncherAsyncGetMsdkWebTokenEncodeUrl PROC
    jmp qword ptr [g_orig_GLauncherAsyncGetMsdkWebTokenEncodeUrl]
GLauncherAsyncGetMsdkWebTokenEncodeUrl ENDP

GLauncherAsyncSetGameHwnd PROC
    jmp qword ptr [g_orig_GLauncherAsyncSetGameHwnd]
GLauncherAsyncSetGameHwnd ENDP

GLauncherReportPlayerAction PROC
    jmp qword ptr [g_orig_GLauncherReportPlayerAction]
GLauncherReportPlayerAction ENDP

END