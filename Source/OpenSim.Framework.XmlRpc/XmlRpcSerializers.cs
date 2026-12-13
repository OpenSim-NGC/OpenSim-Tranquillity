/* Copyright (c) 2026 Legion Builds
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 *
 * The API surface follows XmlRpcCS (Nicholas Christopher), as the solution
 * used it. XML is read and written with XmlRpcCore, used under BSD-3-Clause
 * (ThirdPartyLicenses/XmlRpcCore.txt).
 */

using System.Collections;
using System.Globalization;
using System.Text;
using System.Xml;
using Tokens = XmlRpcCore.XmlRpcXmlTokens;

namespace Nwc.XmlRpc;

/// <summary>
/// Writes values as XML-RPC. The containers are walked here, because XmlRpcCore writes a Hashtable or an ArrayList
/// as its type name; XmlRpcCore writes the leaf values.
/// </summary>
public class XmlRpcSerializer
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public virtual void Serialize(XmlTextWriter output, object obj)
    {
    }

    /// <summary>The object as indented XML.</summary>
    public string Serialize(object obj)
    {
        using MemoryStream buffer = new();
        using (XmlTextWriter writer = new(buffer, Utf8NoBom))
        {
            writer.Formatting = Formatting.Indented;
            writer.Indentation = 4;
            Serialize(writer, obj);
        }
        return Utf8NoBom.GetString(buffer.ToArray());
    }

    public void SerializeObject(XmlTextWriter output, object obj)
    {
        switch (obj)
        {
            case string:
            case byte[]:
            case bool:
            case DateTime:
                XmlRpcCore.XmlRpcSerializer.SerializeObject(output, obj);
                break;
            // Numbers are written here: XmlRpcCore formats them with the thread's culture.
            case int number:
                output.WriteElementString(Tokens.INT, number.ToString(CultureInfo.InvariantCulture));
                break;
            case double real:
                output.WriteElementString(Tokens.DOUBLE, real.ToString(CultureInfo.InvariantCulture));
                break;
            case IDictionary map:
                WriteStruct(output, map);
                break;
            case IList list:
                WriteArray(output, list);
                break;
            case IDictionary<string, object> generic:
                WriteStruct(output, new Hashtable(new Dictionary<string, object>(generic)));
                break;
            // Anything else, null included, is an empty value. A type name is never written.
        }
    }

    /// <summary>The request or response as the bytes that go on the wire: UTF-8, no BOM, not indented.</summary>
    internal byte[] ToBytes(object obj)
    {
        using MemoryStream buffer = new();
        using (XmlTextWriter writer = new(buffer, Utf8NoBom))
            Serialize(writer, obj);
        return buffer.ToArray();
    }

    private protected void WriteValue(XmlTextWriter output, object obj)
    {
        output.WriteStartElement(Tokens.VALUE);
        SerializeObject(output, obj);
        output.WriteEndElement();
    }

    private void WriteStruct(XmlTextWriter output, IDictionary map)
    {
        output.WriteStartElement(Tokens.STRUCT);
        foreach (DictionaryEntry entry in map)
        {
            output.WriteStartElement(Tokens.MEMBER);
            output.WriteElementString(Tokens.NAME, (string)entry.Key);
            WriteValue(output, entry.Value);
            output.WriteEndElement();
        }
        // Always <struct></struct>: the library this replaces drops sibling members after reading <struct />,
        // and peers still run it.
        output.WriteFullEndElement();
    }

    private void WriteArray(XmlTextWriter output, IList list)
    {
        output.WriteStartElement(Tokens.ARRAY);
        output.WriteStartElement(Tokens.DATA);
        foreach (object item in list)
            WriteValue(output, item);
        output.WriteEndElement();
        output.WriteEndElement();
    }
}

public class XmlRpcRequestSerializer : XmlRpcSerializer
{
    public override void Serialize(XmlTextWriter output, object obj)
    {
        XmlRpcRequest request = (XmlRpcRequest)obj;

        output.WriteStartDocument();
        output.WriteStartElement(Tokens.METHOD_CALL);
        output.WriteElementString(Tokens.METHOD_NAME, request.MethodName);
        output.WriteStartElement(Tokens.PARAMS);
        foreach (object parameter in request.Params)
        {
            output.WriteStartElement(Tokens.PARAM);
            WriteValue(output, parameter);
            output.WriteEndElement();
        }
        output.WriteEndElement();
        output.WriteEndElement();
    }
}

public class XmlRpcResponseSerializer : XmlRpcSerializer
{
    public override void Serialize(XmlTextWriter output, object obj)
    {
        XmlRpcResponse response = (XmlRpcResponse)obj;

        output.WriteStartDocument();
        output.WriteStartElement(Tokens.METHOD_RESPONSE);
        if (response.IsFault)
        {
            output.WriteStartElement(Tokens.FAULT);
        }
        else
        {
            output.WriteStartElement(Tokens.PARAMS);
            output.WriteStartElement(Tokens.PARAM);
        }
        WriteValue(output, response.Value);
        output.WriteEndElement();
        if (!response.IsFault)
            output.WriteEndElement();
        output.WriteEndElement();
    }
}
