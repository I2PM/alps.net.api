// Generates src/Alps.Api/Generated/{Vocabulary,Schema,Shapes}.cs from the bundled ontologies (resources/*.owl) and
// the SHACL shapes (resources/pass-shapes.ttl). A port of alps.typescript.api's tools/generate.mjs that writes C#.
// Run after replacing an ontology file:  node tools/generate.mjs
//
// Vocabulary.cs: the IRIs of all ontology terms as constants of the static classes StandardPass and Alps, named like
// their local names (as in alps.java.api, alps.python.api and alps.typescript.api). Schema.cs: what the library needs
// from the ontologies at run time (class and property hierarchies, inverses, disjoint classes, ranges, defined
// classes and object properties, the subjects the ontologies describe), so that no ontology is parsed at run time.
// Shapes.cs: the SHACL shapes as a Turtle string.
//
// The ontologies are read with the RDF/XML parser alps.typescript.api uses (rdfxml-streaming-parser), so the
// generated names, comments and tables are exactly those of the TypeScript library. This project has no npm
// dependencies of its own: the parser is taken from this folder's node_modules if there is one, else from
// ALPS_NODE_MODULES, else from ../../alps.typescript.api/node_modules (next to this repository).
// The generated files are checked in, so building the library needs no Node.js.

import { readFileSync, writeFileSync, mkdirSync, existsSync } from "node:fs";
import { createRequire } from "node:module";
import { fileURLToPath, pathToFileURL } from "node:url";
import { join } from "node:path";

const ROOT = new URL("..", import.meta.url);
const RDF = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
const RDFS = "http://www.w3.org/2000/01/rdf-schema#";
const OWL = "http://www.w3.org/2002/07/owl#";
const OUT = "src/Alps.Api/Generated/";

async function loadParser() {
  const candidates = [
    join(fileURLToPath(ROOT), "node_modules"),
    process.env.ALPS_NODE_MODULES,
    join(fileURLToPath(ROOT), "..", "..", "alps.typescript.api", "node_modules"),
  ].filter(Boolean);
  for (const dir of candidates) {
    if (!existsSync(join(dir, "rdfxml-streaming-parser"))) continue;
    const require = createRequire(pathToFileURL(join(dir, "_")).href);
    return (await import(pathToFileURL(require.resolve("rdfxml-streaming-parser")).href)).RdfXmlParser;
  }
  throw new Error("rdfxml-streaming-parser not found; set ALPS_NODE_MODULES to a node_modules folder that has it");
}

const RdfXmlParser = await loadParser();

const SPECS = [
  { name: "StandardPass", file: "standard_PASS_ont_v_1.1.0.owl", ns: "http://www.i2pm.net/standard-pass-ont#",
    ontology: "http://www.i2pm.net/standard-pass-ont", title: "Standard PASS ontology" },
  { name: "Alps", file: "ALPS_ont_v_0.9.0.owl", ns: "http://www.imi.kit.edu/abstract-pass-ont#",
    ontology: "http://www.imi.kit.edu/abstract-pass-ont", title: "Abstract Layered PASS (ALPS) ontology",
    // In code outside the namespace Alps, "Alps" means the namespace, so the class is also generated as AlpsTerms.
    alias: "AlpsTerms" },
];

const SECTIONS = [
  ["Classes", OWL + "Class"],
  ["Object properties", OWL + "ObjectProperty"],
  ["Datatype properties", OWL + "DatatypeProperty"],
  ["Annotation properties", OWL + "AnnotationProperty"],
  ["Named individuals", OWL + "NamedIndividual"],
];

const KEYWORDS = new Set(("abstract as base bool break byte case catch char checked class const continue decimal default "
  + "delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int "
  + "interface internal is lock long namespace new null object operator out override params private protected public "
  + "readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof "
  + "uint ulong unchecked unsafe ushort using virtual void volatile while").split(" "));

async function parse(file, base) {
  const quads = [];
  const parser = new RdfXmlParser({ baseIRI: base });
  await new Promise((resolve, reject) => {
    parser.on("data", (q) => quads.push(q));
    parser.on("error", reject);
    parser.on("end", resolve);
    parser.write(readFileSync(new URL(`resources/${file}`, ROOT), "utf8"));
    parser.end();
  });
  return quads;
}

function comment(quads, iri) {
  let best;
  for (const q of quads) {
    if (q.subject.value !== iri || q.predicate.value !== RDFS + "comment" || q.object.termType !== "Literal") continue;
    if (!q.object.language || q.object.language.startsWith("en")) { best = q.object.value; break; }
    best ??= q.object.value;
  }
  if (best === undefined) return "";
  let text = best.trim().split(/\s+/).join(" ");
  const dot = text.indexOf(". ");
  if (dot > 0) text = text.slice(0, dot + 1);
  if (text.length > 200) text = text.slice(0, 197) + "...";
  return xml(text);
}

function xml(text) {
  return text.replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;");
}

/** A C# string literal (regular, with escapes). */
function cs(text) {
  let out = '"';
  for (const c of text) {
    const code = c.codePointAt(0);
    if (c === '"') out += '\\"';
    else if (c === "\\") out += "\\\\";
    else if (c === "\n") out += "\\n";
    else if (c === "\r") out += "\\r";
    else if (c === "\t") out += "\\t";
    else if (code < 0x20 || code > 0x7e) {
      // keep the file ASCII: \uXXXX (surrogate pairs as two escapes)
      for (let i = 0; i < c.length; i++) out += "\\u" + c.charCodeAt(i).toString(16).toUpperCase().padStart(4, "0");
    } else out += c;
  }
  return out + '"';
}

const all = [];
let vocab = `// The IRIs of all terms of the bundled ontologies, as plain strings. Each constant is named like the local name
// of its IRI, also where the ontology spells it unusually, so a constant always matches the term in model files.
//
// GENERATED by tools/generate.mjs - do not edit by hand.

namespace Alps.Api
{
`;
for (const spec of SPECS) {
  const quads = await parse(spec.file, spec.ontology);
  all.push(...quads);
  let body = `        /// <summary>Namespace IRI.</summary>\n        public const string NS = ${cs(spec.ns)};\n`;
  const used = new Set(["NS", spec.name, ...(spec.alias ? [spec.alias] : [])]);
  for (const [section, type] of SECTIONS) {
    const terms = [...new Set(quads.filter((q) => q.predicate.value === RDF + "type" && q.object.value === type
        && q.subject.termType === "NamedNode" && q.subject.value.startsWith(spec.ns)).map((q) => q.subject.value))]
      .map((iri) => iri.slice(spec.ns.length))
      .sort((a, b) => a.toLowerCase().localeCompare(b.toLowerCase(), "en"));
    if (!terms.length) continue;
    body += `\n        // ---------------------------------------------------------------- ${section}\n`;
    for (const local of terms) {
      let ident = local.replace(/[^A-Za-z0-9_]/g, "_");
      if (/^[0-9]/.test(ident)) ident = "_" + ident;
      while (used.has(ident)) ident += "_";
      used.add(ident);
      const doc = comment(quads, spec.ns + local);
      const name = KEYWORDS.has(ident) ? "@" + ident : ident;
      body += `\n        /// <summary>${doc || "<c>" + xml(local) + "</c>"}</summary>\n`;
      body += `        public const string ${name} = ${cs(spec.ns + local)};\n`;
    }
  }
  vocab += `    /// <summary>IRIs of the ${spec.title} (${spec.file}).</summary>\n`;
  vocab += `    public static class ${spec.name}\n    {\n${body}    }\n\n`;
  if (spec.alias) {
    vocab += `    /// <summary>\n`;
    vocab += `    /// The same as <see cref="${spec.name}"/>, for code where <c>${spec.name}</c> means the namespace <c>${spec.name}</c>\n`;
    vocab += `    /// (outside the namespace <c>Alps.Api</c>): IRIs of the ${spec.title} (${spec.file}).\n`;
    vocab += `    /// </summary>\n`;
    vocab += `    public static class ${spec.alias}\n    {\n${body}    }\n\n`;
  }
}
vocab = vocab.trimEnd() + "\n}\n";

// ---------------------------------------------------------------- schema
const uri = (t) => t.termType === "NamedNode";
const pairs = (p) => all.filter((q) => q.predicate.value === p && uri(q.subject) && uri(q.object))
  .map((q) => [q.subject.value, q.object.value]);
const uniqueSorted = (list) => [...new Map(list.map((x) => [JSON.stringify(x), x])).values()]
  .sort((a, b) => JSON.stringify(a) < JSON.stringify(b) ? -1 : 1);
const typed = (type) => [...new Set(all.filter((q) => q.predicate.value === RDF + "type" && q.object.value === type
  && uri(q.subject)).map((q) => q.subject.value))].sort();

const schema = {
  SubClassOf: uniqueSorted(pairs(RDFS + "subClassOf")),
  SubPropertyOf: uniqueSorted(pairs(RDFS + "subPropertyOf")),
  InverseOf: uniqueSorted(pairs(OWL + "inverseOf")),
  DisjointWith: uniqueSorted(pairs(OWL + "disjointWith")),
  Range: uniqueSorted(pairs(RDFS + "range")),
  Classes: typed(OWL + "Class"),
  ObjectProperties: typed(OWL + "ObjectProperty"),
  Described: [...new Set(all.filter((q) => uri(q.subject)).map((q) => q.subject.value))].sort(),
};
const DOCS = {
  SubClassOf: "Direct rdfs:subClassOf statements between named classes (sub, super).",
  SubPropertyOf: "Direct rdfs:subPropertyOf statements (sub, super).",
  InverseOf: "owl:inverseOf statements as stated (property, inverse).",
  DisjointWith: "owl:disjointWith statements as stated.",
  Range: "rdfs:range statements with a named class or datatype (property, range).",
  Classes: "All named owl:Class resources.",
  ObjectProperties: "All named owl:ObjectProperty resources.",
  Described: "Every named resource the ontologies make a statement about.",
};
let schemaCs = `// What the library needs from the bundled Standard PASS 1.1.0 and ALPS 0.9.0 ontologies at run time.
//
// GENERATED by tools/generate.mjs - do not edit by hand.

namespace Alps.Api.Generated
{
    internal static class Schema
    {
        /// <summary>The IRIs of the bundled ontologies (owl:imports of a new document).</summary>
        public static readonly string[] OntologyIris = { ${SPECS.map((s) => cs(s.ontology)).join(", ")} };
`;
for (const [key, list] of Object.entries(schema)) {
  schemaCs += `\n        /// <summary>${DOCS[key]}</summary>\n`;
  if (Array.isArray(list[0])) {
    schemaCs += `        public static readonly string[][] ${key} =\n        {\n`;
    for (const [a, b] of list) schemaCs += `            new[] { ${cs(a)}, ${cs(b)} },\n`;
  } else {
    schemaCs += `        public static readonly string[] ${key} =\n        {\n`;
    for (const a of list) schemaCs += `            ${cs(a)},\n`;
  }
  schemaCs += "        };\n";
}
schemaCs += "    }\n}\n";

const shapes = readFileSync(new URL("resources/pass-shapes.ttl", ROOT), "utf8");
const shapesCs = `// The SHACL shapes of the STRUCTURE checks (resources/pass-shapes.ttl).
//
// GENERATED by tools/generate.mjs - do not edit by hand.

namespace Alps.Api.Generated
{
    internal static class Shapes
    {
        /// <summary>The shapes as Turtle.</summary>
        public const string Turtle = ${cs(shapes)};
    }
}
`;

mkdirSync(new URL(OUT, ROOT), { recursive: true });
writeFileSync(new URL(OUT + "Vocabulary.cs", ROOT), vocab);
writeFileSync(new URL(OUT + "Schema.cs", ROOT), schemaCs);
writeFileSync(new URL(OUT + "Shapes.cs", ROOT), shapesCs);
console.log(`schema: ${Object.keys(schema).map((k) => `${k} ${schema[k].length}`).join(", ")}`);
