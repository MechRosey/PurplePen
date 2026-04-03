/* Copyright (c) 2025 MauveMarker contributors
 *
 * Synthesises georeferencing (RealWorldCoords) from a KMZ GroundOverlay
 * LatLonBox, enabling PDF maps from OpenOrienteeringMap to be georeferenced
 * in Purple Pen without requiring an OCAD file.
 */

using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml;
using DotSpatial.Projections;
using PurplePen.MapModel;

namespace PurplePen
{
    /// <summary>
    /// Data extracted from a KMZ GroundOverlay LatLonBox.
    /// </summary>
    public class KmzLatLonBox
    {
        public double North { get; set; }
        public double South { get; set; }
        public double East { get; set; }
        public double West { get; set; }
        public double Rotation { get; set; }
    }

    /// <summary>
    /// Extracts georeferencing from a KMZ file and synthesises RealWorldCoords
    /// compatible with Purple Pen's CoordinateMapper.
    /// </summary>
    public static class KmzGeoReferencer
    {
        /// <summary>
        /// Check if a matching KMZ file exists adjacent to the given file path.
        /// Returns the KMZ path if found, or null if not.
        /// </summary>
        public static string FindAdjacentKmz(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                return null;

            string directory = Path.GetDirectoryName(filePath);
            string baseName = Path.GetFileNameWithoutExtension(filePath);
            string kmzPath = Path.Combine(directory, baseName + ".kmz");

            return File.Exists(kmzPath) ? kmzPath : null;
        }

        /// <summary>
        /// Extract the LatLonBox from a KMZ file's doc.kml GroundOverlay.
        /// </summary>
        public static KmzLatLonBox ExtractLatLonBox(string kmzPath)
        {
            using (ZipArchive zip = ZipFile.OpenRead(kmzPath))
            {
                ZipArchiveEntry kmlEntry = zip.GetEntry("doc.kml");
                if (kmlEntry == null)
                    return null;

                using (Stream stream = kmlEntry.Open())
                {
                    XmlDocument doc = new XmlDocument();
                    doc.Load(stream);

                    XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
                    ns.AddNamespace("kml", "http://www.opengis.net/kml/2.2");

                    XmlNode latLonBox = doc.SelectSingleNode("//kml:LatLonBox", ns);
                    if (latLonBox == null)
                        return null;

                    return new KmzLatLonBox
                    {
                        North = ParseDouble(latLonBox, "kml:north", ns),
                        South = ParseDouble(latLonBox, "kml:south", ns),
                        East = ParseDouble(latLonBox, "kml:east", ns),
                        West = ParseDouble(latLonBox, "kml:west", ns),
                        Rotation = ParseDoubleOrDefault(latLonBox, "kml:rotation", ns, 0.0),
                    };
                }
            }
        }

        /// <summary>
        /// Synthesise RealWorldCoords from a KMZ LatLonBox and the PDF page dimensions.
        /// The page origin (0,0) maps to (west, south) and (pageWidthMm, pageHeightMm) to (east, north),
        /// with the KML rotation applied around the LatLonBox centre.
        /// </summary>
        public static RealWorldCoords SynthesiseRealWorldCoords(
            KmzLatLonBox box,
            double pageWidthMm, double pageHeightMm,
            int mapScale)
        {
            // Choose a UTM zone based on the map centre.
            double centreLon = (box.East + box.West) / 2.0;
            double centreLat = (box.North + box.South) / 2.0;
            int utmZone = (int)Math.Floor((centreLon + 180.0) / 6.0) + 1;
            bool isSouth = centreLat < 0;

            string proj4 = string.Format(
                "+proj=utm +zone={0}{1} +datum=WGS84 +units=m +no_defs",
                utmZone, isSouth ? " +south" : "");

            ProjectionInfo wgs84 = ProjectionInfo.FromProj4String(
                "+proj=longlat +ellps=WGS84 +datum=WGS84 +no_defs");
            ProjectionInfo utm = ProjectionInfo.FromProj4String(proj4);

            // Project LatLonBox corners and centre to UTM.
            double[] blXY = { box.West, box.South };
            double[] trXY = { box.East, box.North };
            double[] centreXY = { centreLon, centreLat };
            double[] blZ = { 0 }, trZ = { 0 }, cZ = { 0 };
            Reproject.ReprojectPoints(blXY, blZ, wgs84, utm, 0, 1);
            Reproject.ReprojectPoints(trXY, trZ, wgs84, utm, 0, 1);
            Reproject.ReprojectPoints(centreXY, cZ, wgs84, utm, 0, 1);
            double cUtmX = centreXY[0], cUtmY = centreXY[1];

            // Apply KML rotation around the UTM centre. KML rotation is CCW positive.
            double rotRad = box.Rotation * Math.PI / 180.0;
            double blUtmX, blUtmY, trUtmX, trUtmY;
            RotateAroundCentre(blXY[0], blXY[1], cUtmX, cUtmY, rotRad, out blUtmX, out blUtmY);
            RotateAroundCentre(trXY[0], trXY[1], cUtmX, cUtmY, rotRad, out trUtmX, out trUtmY);

            double scaleFactor = mapScale / 1000.0;

            // Solve the affine transform from paper space to UTM.
            // Paper (0,0) → rotated BL corner, Paper (pageWidth, pageHeight) → rotated TR corner.
            double dPaperX = pageWidthMm * scaleFactor;
            double dPaperY = pageHeightMm * scaleFactor;
            double dUtmX = trUtmX - blUtmX;
            double dUtmY = trUtmY - blUtmY;

            double denom = dPaperX * dPaperX + dPaperY * dPaperY;
            double cosA = (dUtmX * dPaperX + dUtmY * dPaperY) / denom;
            double sinA = (dUtmY * dPaperX - dUtmX * dPaperY) / denom;

            double angleRad = Math.Atan2(sinA, cosA);
            double realWorldAngle = -angleRad * 180.0 / Math.PI;

            RealWorldCoords coords = new RealWorldCoords();
            coords.RealWorldOn = true;
            coords.RealWorldOffsetX = blUtmX;
            coords.RealWorldOffsetY = blUtmY;
            coords.RealWorldAngle = realWorldAngle;
            coords.GridScaleFactor = 1.0;
            coords.Proj4String = proj4;

            return coords;
        }

        /// <summary>
        /// Convert page size from hundredths-of-inch (as stored in PPEN) to mm,
        /// accounting for landscape orientation.
        /// </summary>
        public static void PageSizeToMm(int pageWidth, int pageHeight, bool pageLandscape,
            out double widthMm, out double heightMm)
        {
            double w = pageWidth / 100.0 * 25.4;
            double h = pageHeight / 100.0 * 25.4;

            if (pageLandscape)
            {
                widthMm = Math.Max(w, h);
                heightMm = Math.Min(w, h);
            }
            else
            {
                widthMm = Math.Min(w, h);
                heightMm = Math.Max(w, h);
            }
        }

        private static void RotateAroundCentre(
            double x, double y, double cx, double cy, double angleRad,
            out double rx, out double ry)
        {
            double dx = x - cx, dy = y - cy;
            rx = cx + dx * Math.Cos(angleRad) - dy * Math.Sin(angleRad);
            ry = cy + dx * Math.Sin(angleRad) + dy * Math.Cos(angleRad);
        }

        private static double ParseDouble(XmlNode parent, string xpath, XmlNamespaceManager ns)
        {
            XmlNode node = parent.SelectSingleNode(xpath, ns);
            if (node == null)
                throw new InvalidOperationException(string.Format("Missing element: {0}", xpath));
            return double.Parse(node.InnerText, CultureInfo.InvariantCulture);
        }

        private static double ParseDoubleOrDefault(XmlNode parent, string xpath, XmlNamespaceManager ns, double defaultValue)
        {
            XmlNode node = parent.SelectSingleNode(xpath, ns);
            if (node == null)
                return defaultValue;
            return double.Parse(node.InnerText, CultureInfo.InvariantCulture);
        }
    }
}
