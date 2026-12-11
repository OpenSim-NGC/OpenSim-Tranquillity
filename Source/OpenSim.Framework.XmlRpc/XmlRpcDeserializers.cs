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
using System.Xml;

namespace Nwc.XmlRpc;

/// <summary>Reads XML-RPC. XmlRpcCore parses the nodes; the containers are handed out as Hashtable and ArrayList.</summary>
public class XmlRpcDeserializer
{
    public virtual object Deserialize(TextReader xmlData)
    {
        return null;
    }

    public object Deserialize(string xmlData)
    {
        return Deserialize(new StringReader(xmlData));
    }

    // Reads the whole document and calls onEnd at each closing element with the last text and value.
    private protected static void Read(TextReader xmlData, Action<string, string, object> onEnd)
    {
        new CoreReader().Run(xmlData, onEnd);
    }

    private sealed class CoreReader : XmlRpcCore.XmlRpcDeserializer
    {
        public void Run(TextReader xmlData, Action<string, string, object> onEnd)
        {
            // XmlTextReader keeps line endings inside strings as they were sent.
            using XmlTextReader reader = new(xmlData) { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

            while (reader.Read())
            {
                bool end = reader.NodeType == XmlNodeType.EndElement;
                if (end && reader.Name == BASE64)
                    _text ??= string.Empty;

                DeserializeNode(reader);

                if (end)
                {
                    Correct(reader.Name);
                    onEnd(reader.Name, _text, _value);
                    if (reader.Name == PARAM)
                    {
                        _value = null;
                        _text = null;
                    }
                }
                else if (reader.NodeType == XmlNodeType.Element && reader.IsEmptyElement)
                {
                    // <struct /> and <array /> are empty containers; XmlRpcCore leaves them unset.
                    if (reader.Name == STRUCT)
                        _value = new Hashtable();
                    else if (reader.Name == ARRAY)
                        _value = new ArrayList();
                }
            }
        }

        private void Correct(string element)
        {
            switch (element)
            {
                // Culture independent. Text that is not a number of the declared type is refused, not read as 0.
                // A boolean number other than 0 or 1 stays the text it was sent as, as the old library read it.
                case BOOLEAN:
                    short flag = short.Parse(_text, CultureInfo.InvariantCulture);
                    _value = flag is 0 or 1 ? flag == 1 : _text;
                    break;
                case INT:
                case ALT_INT:
                    _value = int.Parse(_text, CultureInfo.InvariantCulture);
                    break;
                case DOUBLE:
                    _value = double.Parse(_text, CultureInfo.InvariantCulture);
                    break;
                // Converted as each container closes, so nesting depth costs no stack.
                case STRUCT:
                    if (_value is Dictionary<string, object> map)
                        _value = new Hashtable(map);
                    break;
                case ARRAY:
                    if (_value is List<object> list)
                        _value = new ArrayList(list);
                    break;
            }
        }
    }
}

public class XmlRpcRequestDeserializer : XmlRpcDeserializer
{
    public override object Deserialize(TextReader xmlData)
    {
        XmlRpcRequest request = new();
        Read(xmlData, (element, text, value) =>
        {
            if (element == XmlRpcCore.XmlRpcXmlTokens.METHOD_NAME)
                request.MethodName = text;
            else if (element == XmlRpcCore.XmlRpcXmlTokens.PARAM)
                request.Params.Add(value);
        });
        return request;
    }
}

public class XmlRpcResponseDeserializer : XmlRpcDeserializer
{
    /// <summary>The response, or null when the document holds neither a parameter nor a fault.</summary>
    public override object Deserialize(TextReader xmlData)
    {
        XmlRpcResponse response = null;
        Read(xmlData, (element, text, value) =>
        {
            if (element == XmlRpcCore.XmlRpcXmlTokens.FAULT)
            {
                response ??= new XmlRpcResponse();
                response.Value = value;
                response.IsFault = true;
            }
            else if (element == XmlRpcCore.XmlRpcXmlTokens.PARAM)
            {
                response ??= new XmlRpcResponse();
                response.Value = value;
            }
        });
        return response;
    }
}
