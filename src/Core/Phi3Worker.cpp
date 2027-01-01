// Console helper for the separately signed, local CPU model. No paths, URLs,
// actions or user profile in the protocol. Only the parent supplies the prompt.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <memory>
#include <string>
#include <array>
#include <string_view>
#include "ort_genai_c.h"

namespace {
void check(OgaResult* result) {
    if(result){ OgaDestroyResult(result); throw 1; }
}
template<class T,void (*drop)(T*),class Create>
auto make(Create create){
    T* raw=nullptr;
    check(create(&raw));
    if(!raw) throw 1;
    return std::unique_ptr<T,decltype(drop)>(raw,drop);
}
int summarize(const std::string& prompt){
    auto model=make<OgaModel,OgaDestroyModel>([](auto out){return OgaCreateModel(".",out);});
    auto tokenizer=make<OgaTokenizer,OgaDestroyTokenizer>([&](auto out){return OgaCreateTokenizer(model.get(),out);});
    auto seq=make<OgaSequences,OgaDestroySequences>(OgaCreateSequences);
    check(OgaTokenizerEncode(tokenizer.get(),prompt.c_str(),seq.get()));
    if(OgaSequencesCount(seq.get())!=1)return 4;
    const size_t length=OgaSequencesGetSequenceCount(seq.get(),0);
    if(!length || length>3072)return 5;
    auto params=make<OgaGeneratorParams,OgaDestroyGeneratorParams>([&](auto out){return OgaCreateGeneratorParams(model.get(),out);});
    check(OgaGeneratorParamsSetSearchNumber(params.get(),"max_length",static_cast<double>(length+257)));
    check(OgaGeneratorParamsSetSearchBool(params.get(),"do_sample",false));
    auto gen=make<OgaGenerator,OgaDestroyGenerator>([&](auto out){return OgaCreateGenerator(model.get(),params.get(),out);});
    check(OgaGenerator_AppendTokenSequences(gen.get(),seq.get()));
    std::array<int32_t,256> ids{};
    size_t written=0;
    for(size_t i=0;i<ids.size() && !OgaGenerator_IsDone(gen.get());++i){
        check(OgaGenerator_GenerateNextToken(gen.get()));
        const int32_t* tokens=nullptr;
        size_t count=0;
        check(OgaGenerator_GetNextTokens(gen.get(),&tokens,&count));
        if(!tokens || count!=1)return 61;
        const int32_t t=tokens[0];
        if(t==32000 || t==32001 || t==32007){
            if(!OgaGenerator_IsDone(gen.get()))return 62;
            break;
        }
        ids[written++]=t;
    }
    if(!OgaGenerator_IsDone(gen.get()))return 71;
    if(!written)return 72;
    const char* decoded=nullptr;
    check(OgaTokenizerDecode(tokenizer.get(),ids.data(),written,&decoded));
    if(!decoded)return 73;
    std::string reply(decoded);
    OgaDestroyString(decoded);
    if(reply.empty() || reply.size()>16000 || reply.find("<|")!=std::string::npos)return 74;
    DWORD sent=0;
    return WriteFile(GetStdHandle(STD_OUTPUT_HANDLE),reply.data(),static_cast<DWORD>(reply.size()),&sent,nullptr) && sent==reply.size()?0:8;
}
}
int main(int argc,char**){
    SetErrorMode(SEM_FAILCRITICALERRORS|SEM_NOGPFAULTERRORBOX);
    if(!SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_APPLICATION_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32))return 2;
    if(argc!=1 || GetFileType(GetStdHandle(STD_INPUT_HANDLE))!=FILE_TYPE_PIPE ||
        GetFileType(GetStdHandle(STD_OUTPUT_HANDLE))!=FILE_TYPE_PIPE)return 2;
    wchar_t value[4]{};
    if(GetEnvironmentVariableW(L"ORT_DISABLE_TELEMETRY",value,4)!=1 || value[0]!=L'1')return 2;
    std::array<char,4096> buf{};
    std::string prompt;
    for(;;){
        DWORD read=0;
        if(!ReadFile(GetStdHandle(STD_INPUT_HANDLE),buf.data(),static_cast<DWORD>(buf.size()),&read,nullptr)){
            if(GetLastError()==ERROR_BROKEN_PIPE)break;
            return 2;
        }
        if(!read)break;
        if(prompt.size()+read>26000)return 2;
        prompt.append(buf.data(),read);
    }
    if(!prompt.starts_with("<|system|>") || !prompt.ends_with("<|assistant|>\n") ||
       prompt.find('\0')!=std::string::npos || !MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,prompt.data(),static_cast<int>(prompt.size()),nullptr,0))return 2;
    OgaSetTelemetryEnabled(false);
    int status=3;
    try{ status=summarize(prompt); }catch(...){ }
    OgaShutdown();
    return status;
}
