using System.Net;
using System.Globalization;

namespace Luma;

// Keep the root URL canonical so editing an account preserves its offline directory.
sealed record ServerAddress(string Protocol,string Host,string Port,string Path)
{
    public string Root=>new Uri($"{Protocol}://{Host}:{Port}/{Path.Trim('/')}".TrimEnd('/')+"/").AbsoluteUri;

    public static ServerAddress Parse(string? address,string protocol="HTTPS",string? port=null,string? path=null)
    {
        var value=address?.Trim()??"";
        if(value.Length==0)throw new FormatException("请输入服务器地址");
        var separator=value.IndexOf("://",StringComparison.Ordinal);
        bool complete=separator>=0;
        if(complete){
            protocol=value[..separator].ToUpperInvariant();
            value=value[(separator+3)..];
            port=null;
            path=null;
        }
        if(protocol is not ("HTTP" or "HTTPS"))throw new FormatException("仅支持 HTTP 或 HTTPS");
        int slash=value.IndexOf('/');
        if(slash>=0){path=value[slash..];value=value[..slash];}
        path=path?.Trim().Trim('/')??"";
        if(value.IndexOfAny(['@','?','#','\\','%'])>=0 || path.IndexOfAny(['?','#','\\'])>=0 ||
           value.Any(char.IsWhiteSpace)||path.Any(char.IsControl))
            throw new FormatException("地址不能包含凭据、查询参数、片段或反斜杠");
        if(!value.StartsWith('[')&&value.Count(c=>c==':')>1){
            if(!IPAddress.TryParse(value,out _))throw new FormatException("IPv6 地址请用方括号标注，再填写端口");
            value="["+value+"]";
        }
        int colon=value.LastIndexOf(':');
        if(colon>value.LastIndexOf(']')){
            port=value[(colon+1)..];
            value=value[..colon];
            if(port.Length==0)throw new FormatException("端口不能为空");
        }
        if(string.IsNullOrWhiteSpace(port))port=protocol=="HTTPS"?"443":"80";
        if(!int.TryParse(port.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var number)||number is <1 or >65535)
            throw new FormatException("端口范围为 1 到 65535");
        if(value.Length==0||!Uri.TryCreate($"{protocol}://{value}:{number}/{path}",UriKind.Absolute,out var uri)||
           uri.Host.Length==0||uri.UserInfo.Length!=0||uri.Port!=number)
            throw new FormatException("请检查服务器地址和端口");
        return new(protocol,uri.Host,number.ToString(CultureInfo.InvariantCulture),uri.AbsolutePath.Trim('/'));
    }
}
