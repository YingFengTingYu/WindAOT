(string name,Action run)[] tests=[
("MonoTests.System.Data.DataTableExtensionsTest.AsEnumerable", () => new MonoTests.System.Data.DataTableExtensionsTest().AsEnumerable()),
("MonoTests.System.Data.EnumerableRowCollectionTest.ThenBy", () => new MonoTests.System.Data.EnumerableRowCollectionTest().ThenBy()),
("MonoTests.System.Data.EnumerableRowCollectionTest.QueryWhere", () => new MonoTests.System.Data.EnumerableRowCollectionTest().QueryWhere()),
("MonoTests.System.Data.EnumerableRowCollectionTest.QueryWhereSelectOrderBy", () => new MonoTests.System.Data.EnumerableRowCollectionTest().QueryWhereSelectOrderBy()),
("MonoTests.System.Data.EnumerableRowCollectionTest.QueryWhereSelect", () => new MonoTests.System.Data.EnumerableRowCollectionTest().QueryWhereSelect()),
("MonoTests.System.Data.EnumerableRowCollectionTest.QueryWhereSelectOrderByDescending", () => new MonoTests.System.Data.EnumerableRowCollectionTest().QueryWhereSelectOrderByDescending()),
("MonoTests.System.Data.EnumerableRowCollectionTest.ThenByDescending", () => new MonoTests.System.Data.EnumerableRowCollectionTest().ThenByDescending()),
];
int fails=0; foreach(var (name,run) in tests) {try {run(); Console.WriteLine("PASS "+name);} catch(Exception ex){fails++;Console.WriteLine("FAIL "+name+" "+ex);} } return fails==0?0:1;
