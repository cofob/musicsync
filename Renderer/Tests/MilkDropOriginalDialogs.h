#pragma once
#ifdef __cplusplus
#include <windows.h>
#include <stdio.h>

// A renderer fixture may not wait for interactive error dialogs. Preserve
// their content in its log and return the non-destructive choice.
inline int ReferenceMessageBoxA(HWND, LPCSTR text, LPCSTR title, UINT flags) {
    fprintf(stderr,"MilkDrop dialog: %s: %s\n", title ? title : "", text ? text : "");
    switch (flags & MB_TYPEMASK) {
    case MB_YESNO: case MB_YESNOCANCEL: return IDNO;
    case MB_OKCANCEL: return IDCANCEL;
    default: return IDOK;
    }
}
inline int ReferenceMessageBoxW(HWND hwnd, LPCWSTR text, LPCWSTR title, UINT flags) {
    char utf8[8192]{};
    char caption[512]{};
    if (text) WideCharToMultiByte(CP_UTF8,0,text,-1,utf8,sizeof(utf8),nullptr,nullptr);
    if (title) WideCharToMultiByte(CP_UTF8,0,title,-1,caption,sizeof(caption),nullptr,nullptr);
    return ReferenceMessageBoxA(hwnd,utf8,caption,flags);
}
#undef MessageBox
#define MessageBoxA ReferenceMessageBoxA
#define MessageBoxW ReferenceMessageBoxW
#ifdef UNICODE
#define MessageBox ReferenceMessageBoxW
#else
#define MessageBox ReferenceMessageBoxA
#endif
#endif
