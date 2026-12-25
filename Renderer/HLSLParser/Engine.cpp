
#include "Engine.h"
#include <cctype>

#include <stdio.h>  // vsnprintf
#include <string.h> // strcmp, strcasecmp
#include <stdlib.h>	// strtol
#include <locale.h>
#include <string>

namespace M4 {

// Engine/String.cpp

int String_PrintfArgList(char * buffer, int size, const char * format, va_list args) {

    va_list tmp;
    va_copy(tmp, args);

#if _MSC_VER >= 1400
	int n = vsnprintf_s(buffer, size, _TRUNCATE, format, tmp);
#else
	int n = vsnprintf(buffer, size, format, tmp);
#endif

    va_end(tmp);

	if (n < 0 || n > size) return -1;
	return n;
}

int String_Printf(char * buffer, int size, const char * format, ...) {

    va_list args;
    va_start(args, format);

    int n = String_PrintfArgList(buffer, size, format, args);

    va_end(args);

	return n;
}

int String_FormatFloat(char * buffer, int size, float value) {
    // As a C++ stream writes it, whatever the locale of the program.
    char number[32];
    String_Printf(number, sizeof(number), "%g", value);
    for (char * c = number; *c; ++c) if (*c == ',') *c = '.';
    return String_Printf(buffer, size, "float(%s)", number);
}

int String_FormatDecimals(char * buffer, int size, float value) {
    const int length = String_Printf(buffer, size, "%f", value);
    for (char * c = buffer; *c; ++c) if (*c == ',') *c = '.';
    return length;
}

bool String_Equal(const char * a, const char * b) {
	if (a == b) return true;
	if (a == NULL || b == NULL) return false;
	return strcmp(a, b) == 0;
}

bool String_EqualNoCase(const char * a, const char * b) {
	if (a == b) return true;
	if (a == NULL || b == NULL) return false;
#if _MSC_VER
	return _stricmp(a, b) == 0;
#else
	return strcasecmp(a, b) == 0;
#endif
}

// The number that a C++ stream reads from the start of the text: digits, one point and one exponent. 0 with *end = in when
// these characters are not a whole number, such as "1.0e".
static inline double iss_strtod(const char * in, char ** end) {
    const char * at = in;
    bool point = false, exponent = false, digits = false;
    for (;; ++at) {
        if (isdigit((unsigned char)*at)) digits = true;
        else if (*at == '.' && !point && !exponent) point = true;
        else if ((*at == 'e' || *at == 'E') && !exponent && digits) {
            exponent = true;
            if (at[1] == '+' || at[1] == '-') ++at;
        }
        else break;
    }
    *end = const_cast<char *>(in);
    if (!digits) return 0.0;
    const std::string text(in, at);
    char * stop = NULL;
    double value = strtod(text.c_str(), &stop);
    if (*stop == '.') {
        // The program has a locale with another point.
        std::string local = text;
        local[stop - text.c_str()] = *localeconv()->decimal_point;
        value = strtod(local.c_str(), &stop);
    }
    if (*stop) return 0.0;
    *end = const_cast<char *>(at);
    return value;
}

double String_ToDouble(const char * str, char ** endptr) {
	return iss_strtod(str, endptr);
}

int String_ToInteger(const char * str, char ** endptr) {
	return strtol(str, endptr, 10);
}

//int String_ToIntegerHex(const char * str, char ** endptr) {
//	return strtol(str, endptr, 16);
//}



// Engine/Log.cpp

/// The last error of this thread.
#ifdef __wasi__
// One thread, and no function to destroy its objects.
static std::string Log_Text;
#else
thread_local std::string Log_Text;
#endif

void Log_Error(const char * format, ...) {
    va_list args;
    va_start(args, format);
    Log_ErrorArgList(format, args);
    va_end(args);
}

void Log_ErrorArgList(const char * format, va_list args) {
    char text[512];
    if (String_PrintfArgList(text, sizeof(text), format, args) > 0) Log_Text = text;
}


// Engine/StringPool.cpp

StringPool::StringPool(Allocator * allocator) : stringArray(allocator) {
}
StringPool::~StringPool() {
    for (int i = 0; i < stringArray.GetSize(); i++) {
        free((void *)stringArray[i]);
        stringArray[i] = NULL;
    }
}

const char * StringPool::AddString(const char * string) {
    for (int i = 0; i < stringArray.GetSize(); i++) {
        if (String_Equal(stringArray[i], string)) return stringArray[i];
    }
#if _MSC_VER
    const char * dup = _strdup(string);
#else
    const char * dup = strdup(string);
#endif
    stringArray.PushBack(dup);
    return dup;
}

// @@ From mprintf.cpp
static char *mprintf_valist(int size, const char *fmt, va_list args) {
    ASSERT(size > 0);
    char *res = NULL;
    va_list tmp;

    while (1) {
        res = new char[size];
        if (!res) return NULL;

        va_copy(tmp, args);
        int len = vsnprintf(res, size, fmt, tmp);
        va_end(tmp);

        if ((len >= 0) && (size >= len + 1)) {
            break;
        }

        delete [] res;

        if (len > -1 ) {
            size = len + 1;
        }
        else {
            size *= 2;
        }
    }

    return res;
}

const char * StringPool::AddStringFormatList(const char * format, va_list args) {
    va_list tmp;
    va_copy(tmp, args);
    const char * string = mprintf_valist(256, format, tmp);
    va_end(tmp);

    for (int i = 0; i < stringArray.GetSize(); i++) {
        if (String_Equal(stringArray[i], string)) {
            delete [] string;
            return stringArray[i];
        }
    }

    stringArray.PushBack(string);
    return string;
}

const char * StringPool::AddStringFormat(const char * format, ...) {
    va_list args;
    va_start(args, format);
    const char * string = AddStringFormatList(format, args);
    va_end(args);

    return string;
}

bool StringPool::GetContainsString(const char * string) const {
    for (int i = 0; i < stringArray.GetSize(); i++) {
        if (String_Equal(stringArray[i], string)) return true;
    }
    return false;
}

} // M4 namespace
