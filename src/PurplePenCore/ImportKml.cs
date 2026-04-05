/* Copyright (c) 2025 MauveMarker contributors
 *
 * Imports control positions from a KML file, converting GPS coordinates
 * to paper-space using CoordinateMapper's inverse transform.
 */

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Xml;

namespace PurplePen
{
    // A placemark extracted from a KML file.
    public class KmlPlacemark
    {
        public string Name { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public ControlPointKind Kind { get; set; }
        public string Code { get; set; }  // Only for Normal controls.
    }

    // Parses KML files and converts placemarks to Purple Pen ControlPoints.
    public static class ImportKml
    {
        // Parse a KML file and extract all Placemarks with their coordinates.
        public static List<KmlPlacemark> ParseKml(string kmlPath)
        {
            List<KmlPlacemark> placemarks = new List<KmlPlacemark>();

            XmlDocument doc = new XmlDocument();
            doc.Load(kmlPath);

            XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("kml", "http://www.opengis.net/kml/2.2");

            XmlNodeList placemarkNodes = doc.SelectNodes("//kml:Placemark", ns);
            if (placemarkNodes == null)
                return placemarks;

            foreach (XmlNode node in placemarkNodes) {
                XmlNode nameNode = node.SelectSingleNode("kml:name", ns);
                XmlNode coordNode = node.SelectSingleNode(".//kml:coordinates", ns);

                if (nameNode == null || coordNode == null)
                    continue;

                string name = nameNode.InnerText.Trim();
                string coordText = coordNode.InnerText.Trim();

                // KML coordinates format: longitude,latitude,altitude
                string[] parts = coordText.Split(',');
                if (parts.Length < 2)
                    continue;

                double lon = double.Parse(parts[0], CultureInfo.InvariantCulture);
                double lat = double.Parse(parts[1], CultureInfo.InvariantCulture);

                KmlPlacemark placemark = new KmlPlacemark();
                placemark.Name = name;
                placemark.Longitude = lon;
                placemark.Latitude = lat;
                ClassifyPlacemark(placemark);

                placemarks.Add(placemark);
            }

            return placemarks;
        }

        // Convert parsed KML placemarks to Purple Pen ControlPoints using
        // the CoordinateMapper to transform GPS to paper coordinates.
        public static List<ControlPoint> ConvertToControlPoints(
            List<KmlPlacemark> placemarks, CoordinateMapper coordinateMapper)
        {
            List<ControlPoint> controls = new List<ControlPoint>();

            foreach (KmlPlacemark placemark in placemarks) {
                PointF paperCoord;
                if (!coordinateMapper.GetPaperCoord(placemark.Latitude, placemark.Longitude, out paperCoord))
                    continue;

                ControlPoint control = new ControlPoint(placemark.Kind, placemark.Code, paperCoord);
                controls.Add(control);
            }

            return controls;
        }

        // Classify a placemark name into a ControlPointKind and extract the code.
        private static void ClassifyPlacemark(KmlPlacemark placemark)
        {
            string name = placemark.Name;

            if (name.StartsWith("S", StringComparison.OrdinalIgnoreCase) &&
                name.Length > 1 && char.IsDigit(name[1])) {
                placemark.Kind = ControlPointKind.Start;
                placemark.Code = null;
            }
            else if (name.StartsWith("F", StringComparison.OrdinalIgnoreCase) &&
                     name.Length > 1 && char.IsDigit(name[1])) {
                placemark.Kind = ControlPointKind.Finish;
                placemark.Code = null;
            }
            else {
                placemark.Kind = ControlPointKind.Normal;
                placemark.Code = name;
            }
        }
    }
}
