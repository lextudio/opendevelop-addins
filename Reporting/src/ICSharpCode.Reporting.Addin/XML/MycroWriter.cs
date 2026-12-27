/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 16.03.2014
 * Time: 18:31
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Xml;
using System.Xml.Serialization;

namespace ICSharpCode.Reporting.Addin.XML
{
	/// <summary>
	/// Description of MycroWriter.
	/// </summary>
	public class MycroWriter
	{
		protected virtual string GetTypeName(Type t)
		{
			return t.Name;
		}
		
		public void Save(object obj, XmlWriter writer)
		{
			Type t = obj.GetType();
		
//			writer.WriteStartElement(GetTypeName(t));
//			System.Console.WriteLine("\tSave <{0}>",GetTypeName(t));
			                        
			writer.WriteStartElement(obj.GetType().Name);
			
			var unknown = UnknownElements(obj);
			var written = new HashSet<string>();

			PropertyDescriptorCollection properties = TypeDescriptor.GetProperties(obj);
			PropertyInfo [] propertyInfos = new PropertyInfo[properties.Count];
			
			for (int i = 0;i < properties.Count ; i ++){
				propertyInfos[i] = t.GetProperty(properties[i].Name);
			}
			
			foreach (PropertyInfo info in propertyInfos) {
				if (info ==  null){
					continue;
				}
				if (!info.CanRead) continue;
				
				if (info.GetCustomAttributes(typeof(XmlIgnoreAttribute), true).Length != 0) continue;
				string name = info.Name;
				object val = info.GetValue(obj, null);
				if (val == null) {
					written.Add(name);
					continue;
				}
				if (val is ICollection) {
//					PropertyInfo pinfo = t.GetProperty(info.Name);
//					Console.WriteLine("pinfo {0}",pinfo.Name);
					if (info.Name.StartsWith("Contr",true,CultureInfo.CurrentCulture)) {
						name = "Items";
					}
					writer.WriteStartElement(name);
					foreach (object element in (ICollection)val) {
						Save(element, writer);
					}
					unknown?[name]?.WriteContentTo(writer);

					writer.WriteEndElement();
					written.Add(name);
				} else {
					if (!info.CanWrite) continue;
				
					TypeConverter c = TypeDescriptor.GetConverter(info.PropertyType);
					if (c.CanConvertFrom(typeof(string)) && c.CanConvertTo(typeof(string))) {
						try {
							writer.WriteElementString(info.Name, TextInFile(unknown?[name], c, val) ?? c.ConvertToInvariantString(val));
							written.Add(name);
						} catch (Exception ex) {
							writer.WriteComment(ex.ToString());
						}
					} else if (info.PropertyType == typeof(Type)) {
						writer.WriteElementString(info.Name, ((Type)val).AssemblyQualifiedName);
					} else {
//						System.Diagnostics.Trace.WriteLine("Serialize Pagelayout");
//						writer.WriteStartElement(info.Name);
//						Save(val, writer);
//						writer.WriteEndElement();
					}
				}
			}
			if (unknown != null) {
				foreach (XmlNode element in unknown.ChildNodes) {
					if (!written.Contains(element.LocalName))
						element.WriteTo(writer);
				}
			}
			writer.WriteEndElement();
		}

		/// <summary>
		/// What the file had for a value that is still the same, otherwise null. A font that this computer does not have is replaced when it
		/// is read, so its own name is only there.
		/// </summary>
		static string TextInFile(XmlElement element, TypeConverter converter, object value)
		{
			if (!(element?.FirstChild is XmlText))
				return null;
			try {
				return value.Equals(converter.ConvertFromInvariantString(element.InnerText)) ? element.InnerText : null;
			} catch (Exception) {
				// The reader ignored it too.
				return null;
			}
		}

		static XmlElement UnknownElements(object obj)
		{
			if (!(obj is IKeepsUnknownElements keeper) || keeper.UnknownElements == null)
				return null;
			var document = new XmlDocument();
			document.LoadXml(string.Concat(keeper.UnknownElements));
			return document.DocumentElement;
		}
	}
}
