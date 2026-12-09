using System.Collections.Generic;
using System.Threading;
using Hardened.Generation;
using Hardened.Generation.Models;
using Hardened.Idl;
using Hardened.OpenApi.SourceGenerator;
using Xunit;

namespace Hardened.OpenApi.BuildTask.Tests;

/// <summary>
/// The properties the allocator has to hold, rather than the names it happens to produce today.
/// </summary>
/// <remarks>
/// Ten collisions were fixed one at a time before it was clear they were one missing component. The
/// cases below are those ten, but the two tests that matter most are the invariants: allocated
/// names survive being sanitized again, and they do not depend on the order a document lists things
/// in. Those are what stop the next document finding an eleventh.
/// </remarks>
public class NameAllocatorTests
{
    private static ServiceSpecModel Parse(string yaml)
    {
        var model = OpenApiSpecParser.Parse(yaml, "spec", CancellationToken.None);

        Assert.NotNull(model);

        return model!;
    }

    private static IEnumerable<string> AllNames(ServiceSpecModel model)
    {
        foreach (var schema in model.Schemas)
        {
            yield return schema.Name;

            foreach (var property in schema.Properties)
            {
                yield return property.MemberName;
            }

            foreach (var member in schema.EnumMembers)
            {
                yield return member;
            }
        }

        foreach (var service in model.Services)
        {
            yield return service.TypeBaseName;

            foreach (var operation in service.Operations)
            {
                yield return operation.MethodName;
                yield return operation.ResponseContainerName;
            }
        }
    }

    /// <summary>
    /// The invariant the emitters depend on.
    /// </summary>
    /// <remarks>
    /// Some forty call sites re-derive a name by sanitizing it. That is only safe while sanitizing
    /// an allocated name returns it unchanged - otherwise a call site that re-derives disagrees
    /// with the allocator, which is how two names that were made distinct converge again. It is
    /// also why a disambiguating suffix carries no <c>_</c>.
    /// </remarks>
    [VerifyTest]
    public void EveryAllocatedNameSurvivesBeingSanitizedAgain()
    {
        var model = Parse(Colliding);

        foreach (var name in AllNames(model))
        {
            Assert.Equal(name, NamingHelper.ToPascalCase(name));
        }
    }

    /// <summary>
    /// Reordering a document must not rename anything.
    /// </summary>
    /// <remarks>
    /// Disambiguation is derived from what a thing is rather than from how many names came before
    /// it, so the same document always produces the same names. Without this a consumer's handler
    /// breaks when a vendor reorders their file.
    /// </remarks>
    [VerifyTest]
    public void NamesDoNotDependOnTheOrderTheDocumentListsThings()
    {
        var forward = new List<string>(AllNames(Parse(Colliding)));
        var reversed = new List<string>(AllNames(Parse(CollidingReordered)));

        forward.Sort(System.StringComparer.Ordinal);
        reversed.Sort(System.StringComparer.Ordinal);

        Assert.Equal(forward, reversed);
    }

    /// <summary>
    /// Renaming, not dropping.
    /// </summary>
    /// <remarks>
    /// Every test below asserts that some name is <em>not</em> present, and a schema the parser
    /// silently discarded would satisfy all of them. This is the one that says the document still
    /// produces everything it declares - eight schemas, and the six that had to move are still
    /// reachable under the name they were given.
    /// </remarks>
    [VerifyTest]
    public void CollidingDeclarationsAreRenamedRatherThanDropped()
    {
        var model = Parse(Colliding);

        Assert.Equal(8, model.Schemas.Count);

        foreach (var declared in new[] { "Monitor", "NullTime", "Commit", "Column" })
        {
            Assert.Contains(model.Schemas, schema => schema.Name == declared);
        }

        // The ones that had to move carry the document's name and then their own, so a reader can
        // still tell which declaration a renamed type came from - see SpecNameQualifiesATypeThatHadToMove.
        foreach (var moved in new[] { "MonitorValidator", "DateTime", "JsonElement" })
        {
            Assert.Contains(model.Schemas, schema => schema.Name == "Spec" + moved);
        }
    }

    /// <summary>
    /// What a moved name is called, rather than merely that it moved.
    /// </summary>
    /// <remarks>
    /// The first version of this hashed the same information and produced
    /// <c>DateTimeN9bec7490</c>. It was stable and it was unreadable, and stability was never the
    /// part that was hard - so a name that has to move is qualified by the scope that owns it,
    /// which is the thing that distinguishes it from whatever it collided with.
    /// </remarks>
    [VerifyTest]
    public void ANameThatHadToMoveIsQualifiedByTheScopeThatOwnsIt()
    {
        var model = Parse(Colliding);

        // A schema is qualified by the document. Zoom's DateTime becomes ZoomDateTime; here the
        // document is called "spec".
        Assert.Contains(model.Schemas, schema => schema.Name == "SpecDateTime");

        var commit = Assert.Single(model.Schemas, schema => schema.Name == "Commit");

        // A property is qualified by the type that declares it. Bitbucket's repository.clone
        // becomes RepositoryClone; Jira's toString and GitHub's self-named property likewise.
        var members = commit.Properties.ConvertAll(property => property.MemberName);

        Assert.Contains("CommitClone", members);
        Assert.Contains("CommitToString", members);
        Assert.Contains("CommitCommit", members);

        // An enum member is qualified by its enum.
        var column = Assert.Single(model.Schemas, schema => schema.Name == "Column");

        Assert.Contains("ColumnBucketsCount", column.EnumMembers);

        // A parameter is qualified by where it travels - Kubernetes' two called path.
        var operation = Assert.Single(
            model.Services[0].Operations,
            candidate => candidate.OperationId == "getThing"
        );

        Assert.Contains("queryPath", operation.Parameters.ConvertAll(p => p.MemberName));

        // An operation is the one exception: two ids that collide share a tag, so the tag
        // distinguishes nothing and the route does. This is the name it would have had with no id.
        Assert.Contains(
            model.Services[0].Operations,
            candidate => candidate.MethodName == "DeleteThingsByPath"
        );
    }

    /// <summary>Nothing carries a hash, which is what this replaced.</summary>
    [VerifyTest]
    public void NoAllocatedNameIsAHash()
    {
        var model = Parse(Colliding);

        foreach (var name in AllNames(model))
        {
            Assert.DoesNotMatch("N[0-9a-f]{8}$", name);
        }
    }

    [VerifyTest]
    public void EveryNameIsUniqueWithinItsScope()
    {
        var model = Parse(Colliding);

        var types = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var schema in model.Schemas)
        {
            Assert.True(types.Add(schema.Name), $"duplicate type {schema.Name}");

            var members = new HashSet<string>(System.StringComparer.Ordinal);

            foreach (var property in schema.Properties)
            {
                Assert.True(
                    members.Add(property.MemberName),
                    $"duplicate member {schema.Name}.{property.MemberName}"
                );
            }

            var values = new HashSet<string>(System.StringComparer.Ordinal);

            foreach (var member in schema.EnumMembers)
            {
                Assert.True(values.Add(member), $"duplicate enum member {schema.Name}.{member}");
            }
        }

        var methods = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var service in model.Services)
        {
            foreach (var operation in service.Operations)
            {
                Assert.True(
                    methods.Add(operation.MethodName),
                    $"duplicate method {operation.MethodName}"
                );
            }
        }
    }

    /// <summary>A property may not be named after the type declaring it - CS0542.</summary>
    [VerifyTest]
    public void APropertyIsNeverNamedAfterItsOwnType()
    {
        var model = Parse(Colliding);

        foreach (var schema in model.Schemas)
        {
            foreach (var property in schema.Properties)
            {
                Assert.NotEqual(schema.Name, property.MemberName);
            }
        }
    }

    /// <summary>A property may not be named after a member every type already has - CS0102.</summary>
    [VerifyTest]
    public void APropertyIsNeverNamedAfterAMemberOfObject()
    {
        var model = Parse(Colliding);

        foreach (var schema in model.Schemas)
        {
            foreach (var property in schema.Properties)
            {
                Assert.DoesNotContain(
                    property.MemberName,
                    new[] { "ToString", "Equals", "GetHashCode", "GetType" }
                );
            }
        }
    }

    /// <summary>
    /// The validation generator names a validator after the type it checks, so a schema cannot be
    /// called that - see Sentry's Monitor beside MonitorValidator.
    /// </summary>
    [VerifyTest]
    public void NoTypeIsNamedAfterAnotherTypesGeneratedValidator()
    {
        var model = Parse(Colliding);

        var types = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var schema in model.Schemas)
        {
            types.Add(schema.Name);
        }

        foreach (var name in types)
        {
            if (name.EndsWith("Validator", System.StringComparison.Ordinal))
            {
                Assert.DoesNotContain(name.Substring(0, name.Length - "Validator".Length), types);
            }
        }
    }

    /// <summary>The document's own values are not the allocator's to change.</summary>
    [VerifyTest]
    public void TheDocumentsOwnIdentifiersAreLeftAlone()
    {
        var model = Parse(Colliding);

        var ids = new List<string>();

        foreach (var service in model.Services)
        {
            foreach (var operation in service.Operations)
            {
                ids.Add(operation.OperationId);
            }
        }

        Assert.Contains("deleteThing", ids);
        Assert.Contains("DeleteThing", ids);
    }

    /// <summary>
    /// Every collision the published corpus produced, in one document.
    /// </summary>
    /// <remarks>
    /// <c>Monitor</c>/<c>MonitorValidator</c> is Sentry, <c>NullTime</c>/<c>nullTime</c> is Ory,
    /// <c>deleteThing</c>/<c>DeleteThing</c> is Cloudflare, <c>toString</c> is Jira, the property
    /// named after its type is GitHub, the repeated enum values are Elasticsearch, the empty value
    /// is Docker and Cloudflare, and the two parameters called <c>path</c> are Kubernetes.
    /// </remarks>
    /// <summary>
    /// The response container loses to a schema of the same name.
    /// </summary>
    /// <remarks>
    /// <c>{Operation}Response</c> is one of the commonest schema naming conventions in OpenAPI, and
    /// the container lands in the models namespace beside the schemas - so a contract declaring an
    /// operation <c>sync</c> and a schema <c>SyncResponse</c> emitted the name twice into one
    /// namespace. CS0101 for the duplicate, and CS0556 behind it, because the container's implicit
    /// conversion from the schema became a conversion from itself. The document's own type keeps
    /// the name, as it does against every other generated wrapper here.
    /// </remarks>
    [VerifyTest]
    public void TheResponseContainerLosesItsNameToASchema()
    {
        var model = Parse(ContainerCollision);

        var schema = Assert.Single(model.Schemas, candidate => candidate.Name == "SyncResponse");
        var sync = Operation(model, "Sync");

        Assert.NotNull(schema);
        Assert.Equal("SyncResponseSet", sync.ResponseContainerName);

        // The operation that collides with nothing keeps the derived name, so nothing moved that
        // did not have to.
        Assert.Equal("UnlockResponse", Operation(model, "Unlock").ResponseContainerName);
    }

    private static OperationModel Operation(ServiceSpecModel model, string methodName)
    {
        foreach (var service in model.Services)
        {
            foreach (var operation in service.Operations)
            {
                if (operation.MethodName == methodName)
                {
                    return operation;
                }
            }
        }

        throw new KeyNotFoundException(methodName);
    }

    private const string ContainerCollision = """
        openapi: "3.0.3"
        info: { title: T, version: "1.0" }
        paths:
          /sync:
            post:
              tags: [Sync]
              operationId: sync
              responses:
                '200':
                  description: ok
                  content:
                    application/json:
                      schema: { $ref: '#/components/schemas/SyncResponse' }
                '401':
                  description: unauthorized
                  content:
                    application/json:
                      schema: { $ref: '#/components/schemas/Problem' }
          /unlock:
            post:
              tags: [Sync]
              operationId: unlock
              responses:
                '200':
                  description: ok
                  content:
                    application/json:
                      schema: { $ref: '#/components/schemas/Unlock' }
                '401':
                  description: unauthorized
                  content:
                    application/json:
                      schema: { $ref: '#/components/schemas/Problem' }
        components:
          schemas:
            SyncResponse:
              type: object
              required: [status]
              properties: { status: { type: string } }
            Unlock:
              type: object
              required: [cost]
              properties: { cost: { type: integer } }
            Problem:
              type: object
              required: [title, status]
              properties:
                title: { type: string }
                status: { type: integer }
        """;

    private const string Colliding = """
        openapi: "3.0.3"
        info: { title: T, version: "1.0" }
        paths:
          /things/{path}:
            get:
              tags: [Thing]
              operationId: getThing
              parameters:
                - { name: path, in: path, required: true, schema: { type: string } }
                - { name: path, in: query, schema: { type: string } }
              responses:
                '200': { description: ok }
            delete:
              tags: [Thing]
              operationId: deleteThing
              responses:
                '200': { description: ok }
          /things:
            delete:
              tags: [Thing]
              operationId: DeleteThing
              responses:
                '200': { description: ok }
        components:
          schemas:
            Monitor:
              type: object
              properties: { name: { type: string } }
            MonitorValidator:
              type: object
              properties: { name: { type: string } }
            NullTime:
              type: object
              properties: { at: { type: string } }
            nullTime:
              type: object
              properties: { at: { type: string } }
            Commit:
              type: object
              properties:
                commit: { type: string }
                toString: { type: string }
                clone: { type: string }
                name: { type: string }
                Name: { type: string }
            DateTime:
              type: object
              properties:
                from: { type: string }
                to: { type: string }
            JsonElement:
              type: object
              properties: { raw: { type: string } }
            Column:
              type: string
              enum: ["buckets.count", "buckets_count", "", "bc"]
        """;

    /// <summary>
    /// <c>Clone</c> is not merely taken, it is forbidden: a record may not declare a member of that
    /// name at all (CS8859). Bitbucket declares a property called <c>clone</c>.
    /// </summary>
    [VerifyTest]
    public void NoPropertyIsNamedAfterAMemberARecordReserves()
    {
        var model = Parse(Colliding);

        foreach (var schema in model.Schemas)
        {
            foreach (var property in schema.Properties)
            {
                Assert.NotEqual("Clone", property.MemberName);
                Assert.NotEqual("Deconstruct", property.MemberName);
                Assert.NotEqual("PrintMembers", property.MemberName);
                Assert.NotEqual("EqualityContract", property.MemberName);
            }
        }
    }

    /// <summary>
    /// A schema may not keep a name the type mapper resolves by spelling.
    /// </summary>
    /// <remarks>
    /// The mapper answers to the rendered name, so a schema called <c>DateTime</c> became
    /// <c>System.DateTime</c> everywhere it was referenced and the record it generated was
    /// unreachable. Zoom declares one - and it is a date <em>range</em>, with <c>from</c> and
    /// <c>to</c>, so binding it to the BCL type would have been wrong as well as unbuildable.
    /// </remarks>
    [VerifyTest]
    [Row("DateTime")]
    [Row("DateOnly")]
    [Row("JsonElement")]
    public void NoSchemaKeepsANameThePrimitiveMapperAnswersTo(string reserved)
    {
        var model = Parse(Colliding);

        foreach (var schema in model.Schemas)
        {
            Assert.NotEqual(reserved, schema.Name);
        }
    }

    #region generated error wrappers

    /// <summary>
    /// A named error whose name is free keeps it, and its exception takes the suffixed form.
    /// </summary>
    /// <remarks>
    /// One allocation per distinct error rather than per operation that declares it, which is the
    /// whole of the change: both operations here declare <c>PetMissing</c>, and under the old rule
    /// that was <c>GetPetNotFoundException</c> beside <c>GetPetLabelNotFoundException</c>.
    /// </remarks>
    [VerifyTest]
    public void ANamedErrorGetsOneNameForEveryOperationThatDeclaresIt()
    {
        var errors = Errors(Parse(NamedErrors));

        Assert.All(
            errors.Where(error => error.Name == "PetMissing"),
            error =>
            {
                Assert.Equal("PetMissing", error.TypeName);
                Assert.Equal("PetMissingException", error.ExceptionTypeName);
            }
        );

        Assert.Equal(2, errors.Count(error => error.Name == "PetMissing"));
    }

    /// <summary>
    /// And one whose name a schema already holds moves, rather than the schema moving.
    /// </summary>
    /// <remarks>
    /// The case a Smithy model is in by construction - an error is a named shape, so the payload
    /// record has the plain name already. The document's own type keeps it and the wrapper is
    /// qualified by what distinguishes it: it is the response rather than the payload. The
    /// exception asks for a name nothing else wants and is unaffected.
    /// </remarks>
    [VerifyTest]
    public void AnErrorNamedAfterASchemaMovesAndTheSchemaDoesNot()
    {
        var model = Parse(NamedErrors);

        var error = Errors(model).Single(candidate => candidate.Name == "ApiError");

        Assert.Contains(model.Schemas, schema => schema.Name == "ApiError");
        Assert.Equal("ApiErrorError", error.TypeName);
        Assert.Equal("ApiErrorException", error.ExceptionTypeName);
    }

    /// <summary>
    /// An error that binds to a shipped response is allocated nothing, because nothing is emitted
    /// for it. A name here would be a type the emitters never wrote.
    /// </summary>
    [VerifyTest]
    public void AnErrorThatBindsIsAllocatedNoName()
    {
        var error = Errors(Parse(NamedErrors)).Single(candidate => candidate.StatusCode == 410);

        Assert.Null(error.Name);
        Assert.Null(error.TypeName);
        Assert.Null(error.ExceptionTypeName);
    }

    private static IEnumerable<ErrorResponseModel> Errors(ServiceSpecModel model) =>
        model
            .Services.SelectMany(service => service.Operations)
            .SelectMany(operation => operation.ErrorResponses);

    /// <summary>
    /// Two operations sharing one named error, a named error colliding with a schema, and one that
    /// binds - the three answers, in one document.
    /// </summary>
    private const string NamedErrors = """
        openapi: "3.0.3"
        info: { title: Pets, version: "1.0" }
        paths:
          /pets/{petId}:
            get:
              tags: [Pet]
              operationId: getPet
              responses:
                '200': { description: ok }
                '404': { $ref: '#/components/responses/PetMissing' }
                '409': { $ref: '#/components/responses/ApiError' }
                '410': { description: gone }
          /pets/{petId}/label:
            get:
              tags: [Pet]
              operationId: getPetLabel
              responses:
                '200': { description: ok }
                '404': { $ref: '#/components/responses/PetMissing' }
        components:
          responses:
            PetMissing:
              description: no pet
              content:
                application/json: { schema: { $ref: '#/components/schemas/ApiError' } }
            ApiError:
              description: conflicting
              content:
                application/json: { schema: { $ref: '#/components/schemas/ApiError' } }
          schemas:
            ApiError:
              type: object
              properties: { message: { type: string } }
        """;

    #endregion

    /// <summary>The same document with everything listed the other way round.</summary>
    private const string CollidingReordered = """
        openapi: "3.0.3"
        info: { title: T, version: "1.0" }
        paths:
          /things:
            delete:
              tags: [Thing]
              operationId: DeleteThing
              responses:
                '200': { description: ok }
          /things/{path}:
            delete:
              tags: [Thing]
              operationId: deleteThing
              responses:
                '200': { description: ok }
            get:
              tags: [Thing]
              operationId: getThing
              parameters:
                - { name: path, in: query, schema: { type: string } }
                - { name: path, in: path, required: true, schema: { type: string } }
              responses:
                '200': { description: ok }
        components:
          schemas:
            Column:
              type: string
              enum: ["buckets.count", "buckets_count", "", "bc"]
            JsonElement:
              type: object
              properties: { raw: { type: string } }
            DateTime:
              type: object
              properties:
                to: { type: string }
                from: { type: string }
            Commit:
              type: object
              properties:
                Name: { type: string }
                name: { type: string }
                clone: { type: string }
                toString: { type: string }
                commit: { type: string }
            nullTime:
              type: object
              properties: { at: { type: string } }
            NullTime:
              type: object
              properties: { at: { type: string } }
            MonitorValidator:
              type: object
              properties: { name: { type: string } }
            Monitor:
              type: object
              properties: { name: { type: string } }
        """;
}
